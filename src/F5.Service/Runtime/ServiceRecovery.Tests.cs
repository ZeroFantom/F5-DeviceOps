using F5.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.Http.Json;

internal static partial class ServiceRecovery
{
    /// <summary>Проверяет переход на новый адрес на изолированном HTTP-обработчике, без запросов к сети.</summary>
    static async Task DeliverySelfTest(string root, ServiceSettings before, ServiceSettings after)
    {
        var cancelled = new CancellationToken(canceled: true);
        var monitor = Task.FromCanceled(cancelled);
        await Drain(cancelled, Task.CompletedTask, monitor);
        try
        {
            await Drain(CancellationToken.None, monitor);
            throw new Exception("Unexpected monitor cancellation was ignored");
        }
        catch (OperationCanceledException) { }
        try
        {
            await Drain(cancelled, monitor, Task.FromException(new IOException("fixture")));
            throw new Exception("Session shutdown swallowed a background fault");
        }
        catch (IOException) { }
        var path = Path.Combine(root, "settings.json");
        var origin = ValidateChange(path, before, after);
        var log = NullLogger.Instance;
        var journal = new EventJournal(Path.Combine(root, "journal"));
        journal.Bind(before.Id);
        var id = Guid.NewGuid().ToString("N");
        var result = new JobResult("completed", "fixture only");
        var pending = new PendingResult(id, result);
        var network = new HttpRequestException("fixture");
        var denied = new HttpRequestException("fixture", null, HttpStatusCode.Forbidden);
        var window = new DiscoveryWindow();
        if (window.TryBegin(true,network,0,true) || window.TryBegin(true,network,1,true) ||
            window.TryBegin(false,network,2,true) || window.TryBegin(true,network,3,true) ||
            window.TryBegin(true,network,4,true) || window.TryBegin(true,denied,5,true) ||
            window.TryBegin(true,network,6,true) || window.TryBegin(true,network,7,true) ||
            window.TryBegin(true,network,8,false) || !window.TryBegin(true,network,9,true) ||
            window.TryBegin(true,network,60008,true) || !window.TryBegin(true,network,60009,true))
            throw new Exception("Recovery allowed without three consecutive transport failures or before cooldown");
        window.Reset();
        if (window.TryBegin(true,network,120009,true) || !Available(true,false,null,null) ||
            Available(true,false,id,null) || Available(true,false,id,pending))
            throw new Exception("Recovery must wait for a finished operation and failed transport");

        var handler = new DeliveryFixture();
        using var http = new HttpClient(handler);
        async Task<bool> Send(ServiceSettings cfg) =>
            await pending.Send(http,new Uri(cfg.Server),cfg,journal,log,CancellationToken.None);
        if (await Send(before) || !Available(true,false,id,pending) || Available(false,false,id,pending) ||
            Available(true,true,id,pending) || Available(true,false,null,pending) ||
            Available(true,false,Guid.NewGuid().ToString("N"),pending))
            throw new Exception("Recovery crossed an operation, registration or job boundary");

        foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden,
            HttpStatusCode.Accepted, HttpStatusCode.ServiceUnavailable })
        {
            handler.Status = status;
            if (await Send(after) || Available(true,false,id,pending) || ServiceTransport.Load(path).Settings != before)
                throw new Exception("Failed recovery treated as an acknowledgement");
        }
        handler.Status = HttpStatusCode.OK;
        if (!await Send(after) || !await Send(after) || handler.Deliveries.Count != 6 ||
            handler.Deliveries.Any(call => call.Body != result || call.Uri.AbsolutePath != $"/api/v1/service/{before.Id}/jobs/{id}/result") ||
            handler.Deliveries[0].Uri.Host != new Uri(before.Server).Host ||
            handler.Deliveries.Skip(1).Any(call => call.Uri.Authority != origin.Authority))
            throw new Exception("Service result lost, changed or sent to wrong endpoint");

        var expiredId = Guid.NewGuid().ToString("N");
        handler.Status = HttpStatusCode.NotFound;
        var expired = new PendingResult(expiredId, result);
        if (!await expired.Send(http,origin,after,journal,log,CancellationToken.None) ||
            !await expired.Send(http,origin,after,journal,log,CancellationToken.None) || handler.Deliveries.Count != 7)
            throw new Exception("Terminal server rejection left the job locked or was retried");
        ClientEvent[] events = [];
        await journal.Flush(batch =>
        {
            events = batch.Events;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        if (events.Count(e => e.Code == "job-completed") != 1 ||
            !events.Any(e => e.JobId == id && e.Code == "job-completed") ||
            !events.Any(e => e.JobId == id && e.Code == "result-delivery-failed") ||
            !events.Any(e => e.JobId == expiredId && e.Code == "result-delivery-failed"))
            throw new Exception("Recovery journal did not distinguish acknowledgement and rejection");
        Console.WriteLine("PASS: transport-only recovery of pending Service results, same job, throttle, failures and journal");
    }

    sealed class DeliveryFixture : HttpMessageHandler
    {
        internal HttpStatusCode? Status { get; set; }
        internal List<(Uri Uri, JobResult? Body)> Deliveries { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method != HttpMethod.Post || request.RequestUri == null || request.Content == null)
                throw new InvalidOperationException("Unexpected recovery request");
            Deliveries.Add((request.RequestUri, await request.Content.ReadFromJsonAsync<JobResult>(cancellationToken: ct)));
            if (Status == null) throw new HttpRequestException("fixture");
            return new HttpResponseMessage(Status.Value);
        }
    }
}

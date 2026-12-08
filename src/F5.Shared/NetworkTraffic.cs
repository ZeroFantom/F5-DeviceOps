namespace F5.Shared;
public sealed record NetworkApplication(string Name,double DownloadMbps,double UploadMbps,bool Routing);
public sealed record NetworkSample(string[] LocalIps,double? DownloadMbps,double? UploadMbps,NetworkApplication[] Applications,string ApplicationState,string? PublicIp=null);

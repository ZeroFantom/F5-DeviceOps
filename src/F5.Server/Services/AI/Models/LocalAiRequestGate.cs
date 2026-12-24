/// <summary>Один серверный запрос к локальному AI одновременно, включая редактор сценариев.
 /// Не управляет внешними клиентами LM Studio или фоновым вычислением после отмены HTTP.</summary>
internal static class LocalAiRequestGate {
    internal static readonly SemaphoreSlim Gate=new(1,1);
}

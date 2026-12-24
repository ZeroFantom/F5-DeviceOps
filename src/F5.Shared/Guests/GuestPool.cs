namespace F5.Shared;

/// <summary>Вопрос гостя и материалы, выделенные для одного вычислительного задания.</summary>
public sealed record PoolQuestion(string Id,string Question,string[] Materials);
/// <summary>Ссылка на задание вычислительного пула.</summary>
public sealed record PoolId(string Id);
/// <summary>Текущее состояние исполнителя и идентификатор занятого слота.</summary>
public sealed record PoolWorker(string State,string? ActiveId=null);
/// <summary>Ответ вычислительной станции с идентификатором исходного вопроса.</summary>
public sealed record PoolResult(string Id,string? Answer);
/// <summary>Состояние обработки и доступный гостю ответ.</summary>
public sealed record PoolReply(string State,string? Answer=null);
/// <summary>Вопрос и разрешённые материалы для назначенного исполнителя.</summary>
public sealed record PoolAssignment(string Id,string Question,string[] Materials);

/// <summary>Версия сервера Minecraft и число доступных игровых мест.</summary>
public sealed record MinecraftStatus(string Version,int Players,int Capacity);
/// <summary>Объявленный мир Minecraft с адресом станции и текущей загрузкой.</summary>
public sealed record MinecraftWorld(string Station,string Address,string Version,int Players,int Capacity);

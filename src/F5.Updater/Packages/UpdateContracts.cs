using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

// Контракты локальных журналов и подписанного релиза. Имена и типы полей не изменены.
record Config(string Server,string Id,string Token,bool AllowInsecureLab,string? TlsPin=null);
record Target(string Version,string State,bool Busy,string? RepairId=null,DateTimeOffset? ApplyingSince=null,string? AttemptId=null);
record Manifest(int Schema,string Version,string Architecture,long Size,string Sha256,string[] Components);
record ComponentFingerprint(string Name,int Files,long Bytes,string Sha256,bool Absent=false);
record Transaction(string Version,string Previous,bool Restored=false,ComponentFingerprint[]? Originals=null,string? RepairId=null,ComponentFingerprint[]? Replacements=null,bool? OriginalServiceRunning=null,string? AttemptId=null,bool AppliedWrites=false);
record Report(string Version,string State,string Detail,string? RepairId=null,string? AttemptId=null,string? Milestone=null,bool RollbackVerified=false);

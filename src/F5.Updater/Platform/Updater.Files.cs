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

// Операции с защищёнными каталогами, атомарные маркеры и файловые блокировки.
sealed partial class Updater {
    static void CheckTree(string path){if(!Directory.Exists(path))return;if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Reparse point: "+Path.GetFileName(path));foreach(var f in Directory.EnumerateFiles(path))if((File.GetAttributes(f)&FileAttributes.ReparsePoint)!=0)throw new IOException("Reparse file");foreach(var d in Directory.EnumerateDirectories(path))CheckTree(d);}
    static void DeleteTree(string path){if(Directory.Exists(path)){CheckTree(path);Directory.Delete(path,true);}}
    /// <summary>Записывает маркер через новый временный файл, не повреждая предыдущий при отказе записи.</summary>
    static void Atomic(string path,string content){
        if(File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked marker");
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                var b=System.Text.Encoding.UTF8.GetBytes(content);f.Write(b);f.Flush(true);
            }
            File.Move(temp,path,true);
        }finally{
            try{File.Delete(temp);}catch{/* Do not replace the original write failure. */}
        }
    }
    static void Save<T>(string path,T value)=>Atomic(path,JsonSerializer.Serialize(value,Package.Json));
    static FileStream Lock(string path)=>new(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
}

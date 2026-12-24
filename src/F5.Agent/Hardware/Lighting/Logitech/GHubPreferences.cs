using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace F5.AgentInternal;

// G HUB's store isn't a public configuration API. Recognize only the two known JSON
// fields, never migrate a vendor schema and never write while its owner is running.
internal static class GHubPreferences {
    internal enum State { Unknown, Matches, Different, Applied, LedOnProfileUnknown, LedOffProfileUnknown }
    const int MaxBytes=16*1024*1024;
    static readonly byte[] Bom=[0xef,0xbb,0xbf];

    static State Inspect(byte[] raw,out byte[]? updated,bool prepareUpdate=false){
        updated=null;
        if(raw.Length is 0 or >MaxBytes)return State.Unknown;
        var start=raw.AsSpan().StartsWith(Bom)?3:0;
        var json=new Utf8JsonReader(raw.AsSpan(start));
        if(!json.Read()||json.TokenType!=JsonTokenType.StartObject)return State.Unknown;
        bool manager=false,led=false,persistent=false;
        var changes=new List<(int At,int Length,byte[] Value)>();
        while(json.Read()&&json.TokenType==JsonTokenType.PropertyName){
            var key=json.GetString();
            if(!json.Read())return State.Unknown;
            if(key=="integration_manager_settings"){
                if(manager||json.TokenType!=JsonTokenType.StartObject)return State.Unknown;
                manager=true;
                while(json.Read()&&json.TokenType==JsonTokenType.PropertyName){
                    var flag=json.ValueTextEquals("allowLedSdk"u8);
                    if(!json.Read())return State.Unknown;
                    if(!flag){json.Skip();continue;}
                    if(led||json.TokenType is not (JsonTokenType.True or JsonTokenType.False))return State.Unknown;
                    led=true;
                    if(json.TokenType==JsonTokenType.False)
                        changes.Add((start+(int)json.TokenStartIndex,5,"true"u8.ToArray()));
                }
                if(json.TokenType!=JsonTokenType.EndObject)return State.Unknown;
            }else if(key=="persistent"){
                if(persistent||json.TokenType!=JsonTokenType.StartObject)return State.Unknown;
                persistent=true;
                int at=(int)json.TokenStartIndex;
                if(!json.Read())return State.Unknown;
                if(json.TokenType==JsonTokenType.EndObject)continue;
                if(json.TokenType!=JsonTokenType.PropertyName||!json.ValueTextEquals("id"u8)||
                   !json.Read()||json.TokenType!=JsonTokenType.String||json.ValueSpan.Length>160||
                   !json.Read()||json.TokenType!=JsonTokenType.EndObject)return State.Unknown;
                changes.Add((at+start,(int)json.BytesConsumed-at,"{}"u8.ToArray()));
            }else json.Skip();
        }
        if(!led||json.TokenType!=JsonTokenType.EndObject||json.Read())return State.Unknown;
        // Some clients omit persistent when the user selects None. The missing
        // field alone cannot prove that state. Preserve the explicit SDK flag
        // and require a UI readback for the profile. Never synthesize this field.
        if(!persistent)return changes.Count==0?State.LedOnProfileUnknown:State.LedOffProfileUnknown;
        if(changes.Count==0)return State.Matches;
        // The background monitor and every mouse colour request are read-only.
        // Do not copy the entire vendor profile to prepare an unused replacement.
        if(!prepareUpdate)return State.Different;
        using var buffer=new MemoryStream(raw.Length);
        int offset=0;
        foreach(var edit in changes){
            buffer.Write(raw,offset,edit.At-offset);
            buffer.Write(edit.Value);
            offset=edit.At+edit.Length;
        }
        buffer.Write(raw,offset,raw.Length-offset);
        updated=buffer.ToArray();
        return State.Different;
    }

    // Only the most recent data row is active. Preserve the original storage class,
    // BOM, whitespace and every byte outside the two settings, including account data.
    static State Read(SqliteConnection db,SqliteTransaction? tx,out long id,out bool blob,out byte[]? bytes,bool prepareUpdate=false){
        id=0;blob=false;bytes=null;
        using var command=db.CreateCommand();
        command.Transaction=tx;
        command.CommandText="""
            SELECT rowid,typeof(file),CASE WHEN length(CAST(file AS BLOB)) BETWEEN 1 AND $limit
                THEN CAST(file AS BLOB) END FROM data ORDER BY rowid DESC LIMIT 1
            """;
        command.Parameters.AddWithValue("$limit",MaxBytes);
        using var row=command.ExecuteReader();
        if(!row.Read()||row.IsDBNull(2)||row.GetString(1) is not ("blob" or "text"))return State.Unknown;
        id=row.GetInt64(0);blob=row.GetString(1)=="blob";
        return Inspect((byte[])row[2],out bytes,prepareUpdate);
    }
    static State Sync(SqliteConnection db,Func<bool>? mayWrite){
        using var cmd=db.CreateCommand();
        cmd.CommandText="PRAGMA trusted_schema=OFF;";
        cmd.ExecuteNonQuery();
        var state=Read(db,null,out _,out _,out _);
        if(state!=State.Different||mayWrite==null||!mayWrite())return state;
        using var tx=db.BeginTransaction(deferred:false);
        cmd.Transaction=tx;
        cmd.CommandText="SELECT count(*) FROM sqlite_schema WHERE tbl_name='data' AND type='trigger'";
        if((long)cmd.ExecuteScalar()! !=0)return State.Unknown;
        state=Read(db,tx,out long id,out bool blob,out var bytes,prepareUpdate:true);
        if(state!=State.Different||bytes==null||!mayWrite())return state;
        cmd.CommandText="UPDATE data SET file=$file WHERE rowid=$id";
        cmd.Parameters.AddWithValue("$file",blob?bytes:Encoding.UTF8.GetString(bytes));
        cmd.Parameters.AddWithValue("$id",id);
        if(cmd.ExecuteNonQuery()!=1||Read(db,tx,out var check,out var kind,out _)!=State.Matches||
            check!=id||kind!=blob||!mayWrite())return State.Different;
        tx.Commit();
        return State.Applied;
    }
    static bool Closed(){
        foreach(var name in new[]{"lghub","lghub_agent","lghub_system_tray","lghub_installer"}){
            var found=Process.GetProcessesByName(name);
            foreach(var p in found)p.Dispose();
            if(found.Length!=0)return false;
        }
        return true;
    }
    internal static State Check(Func<bool> authorized){
        try{
            if(!OperatingSystem.IsWindows()||!GuestUiAutomation.GuestDesktop())return State.Unknown;
            var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LGHUB","settings.db");
            bool Safe()=>DesktopShortcutRepair.Local(path)&&DesktopShortcutRepair.NoLinks(path)&&new FileInfo(path).Length is >0 and <=268435456&&
                new[]{"-journal","-wal","-shm"}.All(s=>!File.Exists(path+s)||DesktopShortcutRepair.NoLinks(path+s));
            if(!Safe()||!authorized())return State.Unknown;
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=path,Mode=SqliteOpenMode.ReadOnly,
                Pooling=false,Cache=SqliteCacheMode.Private,DefaultTimeout=1
            }.ToString());
            db.Open();
            return Sync(db,null);
        }catch(Exception e)when(e is SqliteException or IOException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception){return State.Unknown;}
    }

    internal static void SelfTest(){
        const string example="""{"persistent_features":{"assignments":[1]}, "persistent":{"id":"fixture"}, "integration_manager_settings":{"allowLedSdk":false,"extra":2},"profiles":{"keep":true}}""";
        var expected=example.Replace("{\"id\":\"fixture\"}","{}").Replace(":false",":true");
        foreach(bool blob in new[]{true,false}){
            using var db=new SqliteConnection("Data Source=:memory:");
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="CREATE TABLE data(_id INTEGER PRIMARY KEY, file BLOB NOT NULL); INSERT INTO data(file) VALUES ('older'),($original)";
            var input=(blob?"\uFEFF":"")+example;
            cmd.Parameters.AddWithValue("$original",blob?Encoding.UTF8.GetBytes(input):input);
            cmd.ExecuteNonQuery();
            cmd.Parameters.Clear();
            cmd.CommandText="PRAGMA query_only=ON";
            cmd.ExecuteNonQuery();
            if(Inspect(Encoding.UTF8.GetBytes(input),out var pending)!=State.Different||pending!=null||
               Sync(db,null)!=State.Different)
                throw new InvalidOperationException("Mouse preference checks must remain read-only");
            cmd.CommandText="PRAGMA query_only=OFF";
            cmd.ExecuteNonQuery();
            int checks=0;
            if(Sync(db,null)!=State.Different||Sync(db,()=>++checks<3)!=State.Different||
               Sync(db,null)!=State.Different||Sync(db,()=>true)!=State.Applied||Sync(db,()=>true)!=State.Matches)
                throw new InvalidOperationException("G HUB preferences verification");
            cmd.CommandText="SELECT CAST(file AS TEXT) FROM data ORDER BY rowid";
            using var rows=cmd.ExecuteReader();
            if(!rows.Read()||rows.GetString(0)!="older"||!rows.Read()||rows.GetString(0)!=(blob?"\uFEFF":"")+expected)
                throw new InvalidOperationException("G HUB unrelated settings changed");
        }
        foreach(var value in new[]{example.Replace("false","1"),example.Replace("allowLedSdk","other"),
            example.Replace("\"id\":","\"extra\":1,\"id\":"),example.Replace("false","true,\"allowLedSdk\":false"),"{}"}){
            if(Inspect(Encoding.UTF8.GetBytes(value),out _)!=State.Unknown)throw new InvalidOperationException("Unknown G HUB schema");
        }
        var omitted=example.Replace("\"persistent\":{\"id\":\"fixture\"}, ","");
        foreach(var (raw,state) in new[]{(omitted,State.LedOffProfileUnknown),(omitted.Replace("false","true"),State.LedOnProfileUnknown)}){
            if(Inspect(Encoding.UTF8.GetBytes(raw),out var patch,prepareUpdate:true)!=state||patch!=null)
                throw new InvalidOperationException("An omitted persistent profile must be verified by G HUB");
        }
        Console.WriteLine("PASS: G HUB RGB preferences, TEXT/BLOB, cancellation rollback, unrelated profiles and unknown layouts");
    }
}

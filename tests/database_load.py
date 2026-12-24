"""Synthetic SQLite-only comparison, not a C# or network benchmark."""
import pathlib,re,sqlite3,tempfile,time,statistics,json
root=pathlib.Path(__file__).resolve().parents[1]
s=(root/'src/F5.Server/Persistence/Sqlite/Database.cs').read_text(); schema=re.search(r'Schema="""(.*?)""";',s,re.S)[1]
def sql(prefix):
    found=[q for q in re.findall(r'"([^"\n]+)"',s) if q.startswith(prefix)]
    assert len(found)==1,(prefix,found)
    return found[0]
old=['DELETE FROM hardware_points WHERE id=$id AND (at<$cut OR at IN (SELECT at FROM hardware_points WHERE id=$id ORDER BY at DESC LIMIT -1 OFFSET 1440))','DELETE FROM events WHERE pc=$id AND (received<$cut OR seq IN (SELECT seq FROM events WHERE pc=$id ORDER BY received DESC,seq DESC LIMIT -1 OFFSET 2000))']
new=[sql('DELETE FROM hardware_points WHERE id=$id AND at<MAX'),sql('DELETE FROM events WHERE pc=$id AND received<'),sql('DELETE FROM events WHERE pc=$id AND (received,seq)')]
N=100; cycles=4
with tempfile.TemporaryDirectory() as d:
    original=sqlite3.connect(pathlib.Path(d)/'base.db'); original.executescript(schema)
    original.executemany('INSERT INTO hardware_points VALUES(?,?,?)',((str(i),t,'{}') for i in range(N) for t in range(1440)))
    original.executemany('INSERT INTO events(pc,source,event_id,received,payload) VALUES(?,?,?,?,?)',((str(i),'agent',str(t),t//2,'{}') for i in range(N) for t in range(2000))); original.commit()
    results={};states=[]
    for name,queries in [('before',old),('after',new)]:
        c=sqlite3.connect(pathlib.Path(d)/(name+'.db'));original.backup(c);assert c.execute('PRAGMA journal_mode=WAL').fetchone()[0]=='wal';c.execute('PRAGMA synchronous=FULL'); timings=[]
        for step in range(cycles):
            for i in range(N):
                pc=str(i);start=time.perf_counter()
                with c:
                    c.execute('INSERT INTO hardware_points VALUES(?,?,?)',(pc,1440+step,'{}'))
                    c.execute('INSERT INTO events(pc,source,event_id,received,payload) VALUES(?,?,?,?,?)',(pc,'agent',f'new{step}',1000+step//2,'{}'))
                    for q in queries:c.execute(q,{'id':pc,'cut':step+1})
                timings.append((time.perf_counter()-start)*1000)
        states.append((c.execute('SELECT * FROM hardware_points ORDER BY id,at').fetchall(),c.execute('SELECT * FROM events ORDER BY seq').fetchall()))
        assert c.execute('PRAGMA integrity_check').fetchone()==('ok',)
        results[name]={'transactions':len(timings),'total_ms':round(sum(timings),2),'median_ms':round(statistics.median(timings),3),'p95_ms':round(sorted(timings)[int(.95*(len(timings)-1))],3)};c.close()
    assert states[0]==states[1], 'Retention produced different data';original.close()
print(json.dumps({'pcs':N,'cycles':cycles,'sqlite':sqlite3.sqlite_version,'result':results,'same_retention':True},indent=2))

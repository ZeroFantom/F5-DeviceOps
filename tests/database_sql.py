"""Exercise the actual SQL literals using Python SQLite, not the C# provider."""
import pathlib, re, sqlite3, tempfile
source=(pathlib.Path(__file__).resolve().parents[1]/'src/F5.Server/Persistence/Sqlite/Database.cs').read_text()
schema=re.search(r'Schema="""(.*?)""";',source,re.S)[1]
def sql(prefix):
    matches=[s for s in re.findall(r'"([^"\n]+)"',source) if s.startswith(prefix)]
    assert len(matches)==1,(prefix,matches)
    return matches[0]
with tempfile.TemporaryDirectory() as d:
    db=pathlib.Path(d)/'deviceops.sqlite3'
    c=sqlite3.connect(db)
    assert c.execute('PRAGMA journal_mode=WAL').fetchone()[0]=='wal'
    c.executescript(schema)
    c.execute('PRAGMA user_version=1')
    upsert=sql('INSERT INTO agents(id,payload) VALUES($id,$p) ON')
    c.executemany(upsert,[{'id':'a','p':'old'},{'id':'b','p':'other'}]);c.commit()
    c.execute(upsert,{'id':'a','p':'new'});c.commit()
    assert dict(c.execute('SELECT id,payload FROM agents'))=={'a':'new','b':'other'}
    insert=sql('INSERT OR IGNORE INTO events')
    for i in range(2100):c.execute(insert,{'pc':'a','source':'agent','id':str(i),'at':i,'p':str(i)})
    c.execute(insert,{'pc':'a','source':'agent','id':'2099','at':99999,'p':'duplicate'})
    assert c.execute('SELECT count(*) FROM events').fetchone()[0]==2100
    c.execute(sql('DELETE FROM events WHERE pc=$id AND received<'),{'id':'a','cut':0})
    c.execute(sql('DELETE FROM events WHERE pc=$id AND (received,seq)'),{'id':'a'})
    assert c.execute('SELECT count(*),min(received),max(received) FROM events').fetchone()==(2000,100,2099)
    point=sql('INSERT INTO hardware_points')
    c.executemany(point,({'id':'a','at':i,'p':str(i)} for i in range(1500)))
    c.execute(sql('DELETE FROM hardware_points WHERE id='),{'id':'a','cut':0})
    assert c.execute('SELECT count(*),min(at),max(at) FROM hardware_points').fetchone()==(1440,60,1499)
    c.execute(sql('DELETE FROM hardware_points WHERE id='),{'id':'a','cut':1000})
    assert c.execute('SELECT count(*) FROM hardware_points').fetchone()[0]==500
    c.commit()
    reader=sqlite3.connect(db);reader.execute('BEGIN');assert reader.execute('SELECT payload FROM agents WHERE id=?',('a',)).fetchone()==('new',)
    c.execute(upsert,{'id':'a','p':'later'});c.commit()
    assert reader.execute('SELECT payload FROM agents WHERE id=?',('a',)).fetchone()==('new',);reader.close()
    c.execute(upsert,{'id':'a','p':'failed'});c.rollback();c.close()
    c=sqlite3.connect(db);assert c.execute('PRAGMA user_version').fetchone()==(1,)
    assert c.execute('SELECT payload FROM agents WHERE id=?',('a',)).fetchone()==('later',)
    plan=c.execute('EXPLAIN QUERY PLAN SELECT payload FROM events WHERE pc=? AND received>=? ORDER BY received DESC,seq DESC LIMIT 200',('a',0)).fetchall()
    assert any('ix_events_pc_received' in str(row) for row in plan),plan
    assert c.execute('PRAGMA integrity_check').fetchone()==('ok',);c.close()
print('PASS: SQLite schema, per-PC upsert, deduplication, retention, WAL snapshot, rollback, persistence and indexed lookup')

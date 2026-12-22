using StackExchange.Redis;
using System.Text.Json;

sealed class Lru(int capacity)
{
    readonly Dictionary<string,LinkedListNode<(string Key,object Data,long Deadline)>> index=new();
    readonly LinkedList<(string Key,object Data,long Deadline)> list=new();
    public int Count { get {lock(index) return index.Count;} }
    public T? Get<T>(string key) where T:class
    {
        lock(index)
        {
            if (!index.TryGetValue(key,out var n)) return null;
            list.Remove(n);
            if (n.Value.Deadline<=Environment.TickCount64) {index.Remove(key);return null;}
            list.AddFirst(n);
            return (T)n.Value.Data;
        }
    }
    public void Put(string key,object value,int seconds)
    {
        lock(index)
        {
            if (index.Remove(key,out var old)) list.Remove(old);
            index[key]=list.AddFirst((key,value,Environment.TickCount64+seconds*1000L));
            if (index.Count>capacity) {index.Remove(list.Last!.Value.Key);list.RemoveLast();}
        }
    }
    public void Clear() {lock(index){index.Clear();list.Clear();}}
}

sealed class Shared : IDisposable
{
    readonly bool enabled=bool.Parse(Settings.Get("VALKEY_ENABLED","false"));
    readonly string prefix=Settings.Get("VALKEY_KEY_PREFIX","sanctum:geoip:")+"v1:";
    ConnectionMultiplexer? connection;
    long retry;
    public long Errors;
    public string State => !enabled?"disabled":connection?.IsConnected==true?"connected":"offline";
    public Shared() { if(enabled) _=Connect(); }
    async Task Connect()
    {
        while(true)
        {
            try
            {
                var config=new ConfigurationOptions
                {
                    AbortOnConnectFail=false,ConnectTimeout=1200,ConnectRetry=1,AsyncTimeout=500,
                    Password=Settings.Secret("valkey","VALKEY_PASSWORD"),
                    Ssl=bool.Parse(Settings.Get("VALKEY_TLS","false")),
                    DefaultDatabase=int.Parse(Settings.Get("VALKEY_DB","0")),
                    EndPoints={{Settings.Get("VALKEY_HOST","valkey"),Settings.Number("VALKEY_PORT",6379,65535)}}
                };
                connection=await ConnectionMultiplexer.ConnectAsync(config);
                return;
            }
            catch {Interlocked.Increment(ref Errors); await Task.Delay(30000);}
        }
    }
    IDatabase? Db => connection?.IsConnected==true && Environment.TickCount64>=Interlocked.Read(ref retry)
        ? connection.GetDatabase():null;
    void Failed(){Interlocked.Increment(ref Errors);Interlocked.Exchange(ref retry,Environment.TickCount64+15000);}
    public async Task<T?> Get<T>(string key) where T:class
    {
        try
        {
            if (Db is not {} db) return null;
            var v=await db.StringGetAsync(prefix+key);
            return v.IsNull?null:JsonSerializer.Deserialize<T>(v.ToString());
        }
        catch {Failed();return null;}
    }
    public async Task Put<T>(string key,T value,int seconds)
    {
        try
        {
            if (Db is {} db)
                await db.StringSetAsync(prefix+key,JsonSerializer.Serialize(value),TimeSpan.FromSeconds(seconds));
        }
        catch {Failed();}
    }
    public void Dispose()=>connection?.Dispose();
}

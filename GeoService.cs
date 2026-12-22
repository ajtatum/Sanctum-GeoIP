using System.Diagnostics;

record Place(bool Found=false,string? CountryCode=null,string? Country=null,string? Continent=null,
    string? Region=null,string? City=null,double? Latitude=null,double? Longitude=null,
    double? Accuracy=null,string? Zone=null);
record Network(bool Found=false,long? Asn=null,string? Organization=null);

sealed class GeoService : IDisposable
{
    readonly object gate=new();
    readonly SemaphoreSlim[] stripes=Enumerable.Range(0,128).Select(_=>new SemaphoreSlim(1,1)).ToArray();
    readonly Lru memory=new(Settings.Number("MEMORY_CACHE_MAX_SIZE",10000)*2);
    readonly bool local=bool.Parse(Settings.Get("MEMORY_CACHE_ENABLED","true"));
    readonly int localTtl=Settings.Number("MEMORY_CACHE_TTL",3600);
    readonly int negative=Settings.Number("NEGATIVE_CACHE_TTL",3600);
    readonly int cityTtl=Settings.Number("GEOIP_CACHE_TTL",604800);
    readonly int asnTtl=Settings.Number("ASN_CACHE_TTL",86400);
    readonly Shared shared=new();
    readonly string dir=Settings.Get("GEOIP_DB_DIR","/db");
    Readers? current;
    (long,long) stamp;
    long nextCheck,hits,remote,misses,total,elapsed,errors,reloadErrors;
    DateTimeOffset? last;
    static long Now=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    Readers Snapshot()
    {
        lock(gate)
        {
            if(Environment.TickCount64>=nextCheck)
            {
                nextCheck=Environment.TickCount64+15000;
                try
                {
                    var c=Path.Combine(dir,"GeoLite2-City.mmdb");
                    var a=Path.Combine(dir,"GeoLite2-ASN.mmdb");
                    var changed=(File.GetLastWriteTimeUtc(c).Ticks,File.GetLastWriteTimeUtc(a).Ticks);
                    if(current==null || stamp!=changed)
                    {
                        var fresh=new Readers(c,a);
                        var old=current;
                        current=fresh; stamp=changed; last=DateTimeOffset.UtcNow;
                        memory.Clear(); old?.Dispose();
                    }
                }
                catch(Exception e)
                {
                    reloadErrors++;
                    Console.Error.WriteLine("Retaining last valid readers. Reload failed: "+e.GetType().Name);
                }
            }
            return current ?? throw new InvalidOperationException("No valid MMDB files");
        }
    }
    public bool Ready()
    {
        try {var r=Snapshot(); return Now-Math.Min(r.CityEpoch,r.AsnEpoch)<14*86400;}
        catch {return false;}
    }

    async Task<T> Part<T>(Readers r,string key,int ttl,Func<T> read,Func<T,bool> found) where T:class
    {
        if(local && memory.Get<T>(key) is {} cached){Interlocked.Increment(ref hits);return cached;}
        var value=await shared.Get<T>(key);
        if(value==null)
        {
            lock(gate)
            {
                if(r!=current) throw new GenerationChanged();
                value=read();
            }
            Interlocked.Increment(ref misses);
            await shared.Put(key,value,found(value)?ttl:negative);
        }
        else Interlocked.Increment(ref remote);
        if(local) memory.Put(key,value,Math.Min(localTtl,found(value)?ttl:negative));
        return value;
    }
    sealed class GenerationChanged:Exception {}
    public async Task<object> Lookup(string ip)
    {
        var start=Stopwatch.GetTimestamp();
        var mutex=stripes[ip.GetHashCode()&127];
        await mutex.WaitAsync();
        try
        {
            for(;;)
            {
                var r=Snapshot();
                try
                {
                    var c=await Part(r,$"city:{r.CityEpoch}:{ip}",cityTtl,()=>r.ReadCity(ip),x=>x.Found);
                    var a=await Part(r,$"asn:{r.AsnEpoch}:{ip}",asnTtl,()=>r.ReadAsn(ip),x=>x.Found);
                    lock(gate) if(current!=r) continue;
                    return new {ip,found=c.Found||a.Found,country_code=c.CountryCode,country=c.Country,
                        continent=c.Continent,region=c.Region,city=c.City,latitude=c.Latitude,longitude=c.Longitude,
                        accuracy_km=c.Accuracy,timezone=c.Zone,asn=a.Asn,organization=a.Organization,
                        db_age_seconds=new Dictionary<string,long>{{"City",Now-r.CityEpoch},{"ASN",Now-r.AsnEpoch}}};
                }
                catch(GenerationChanged){continue;}
            }
        }
        catch {Interlocked.Increment(ref errors);throw;}
        finally
        {
            mutex.Release();Interlocked.Increment(ref total);
            Interlocked.Add(ref elapsed,Stopwatch.GetTimestamp()-start);
        }
    }
    public object Stats()
    {
        var ready=Ready();
        lock(gate)
        {
            var count=hits+remote+misses;
            return new {ready,total_lookups=total,errors,memory_entries=memory.Count,memory_hits=hits,
                valkey_hits=remote,misses,hit_percent=count==0?0:Math.Round(100d*(hits+remote)/count,2),
                mean_ms=total==0?0:Math.Round(elapsed*1000d/Stopwatch.Frequency/total,3),
                valkey=shared.State,valkey_errors=shared.Errors,last_reload=last,reload_errors=reloadErrors,
                city_age_seconds=Now-current?.CityEpoch,asn_age_seconds=Now-current?.AsnEpoch};
        }
    }
    public void Dispose(){current?.Dispose();shared.Dispose();}
}

#if DEBUG
using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using MaxMind.GeoIP2;

// Runs only during local development. Docker uses the separate geoipupdate service.
sealed class LocalUpdate(ILogger<LocalUpdate> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (Settings.Get("GEOIP_AUTO_DOWNLOAD","true").Equals("false",StringComparison.OrdinalIgnoreCase)) return;
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections=5 })
            { Timeout = TimeSpan.FromMinutes(4) };
        while (!stop.IsCancellationRequested)
        {
            foreach (var edition in new[]{"GeoLite2-City","GeoLite2-ASN"})
            {
                try { await Update(client,edition,stop); }
                catch(OperationCanceledException) when (stop.IsCancellationRequested) {return;}
                catch(Exception ex)
                {
                    log.LogWarning("Could not refresh {Edition} ({Reason}). Check connectivity, disk access and MaxMind credentials. Existing database retained.",
                        edition,ex.GetType().Name);
                }
            }
            await Task.Delay(TimeSpan.FromHours(6),stop);
        }
    }

    static bool Valid(string path,string edition)
    {
        if (!File.Exists(path)) return false;
        try
        {
            using var reader=new DatabaseReader(path);
            if (edition=="GeoLite2-City") reader.TryCity(System.Net.IPAddress.Loopback,out _);
            else reader.TryAsn(System.Net.IPAddress.Loopback,out _);
            return reader.Metadata.BuildDate.ToUniversalTime() > DateTime.UtcNow.AddDays(-14);
        }
        catch {return false;}
    }

    async Task Update(HttpClient client,string edition,CancellationToken stop)
    {
        var dir=Settings.Get("GEOIP_DB_DIR","databases");
        Directory.CreateDirectory(dir);
        var path=Path.Combine(dir,edition+".mmdb");
        if(File.GetLastWriteTimeUtc(path)>DateTime.UtcNow.AddDays(-1) && Valid(path,edition))
        {
            log.LogInformation("{Edition} is current",edition);
            return;
        }
        var id=Settings.Get("MAXMIND_ACCOUNT_ID","").Trim();
        var key=Settings.Get("MAXMIND_LICENSE_KEY","").Trim();
        if(id.Length==0 || key.Length==0)
        {
            log.LogWarning("Set MAXMIND_ACCOUNT_ID and MAXMIND_LICENSE_KEY in .env to download {Edition}",edition);
            return;
        }
        using var req=new HttpRequestMessage(HttpMethod.Get,
            $"https://download.maxmind.com/geoip/databases/{edition}/download?suffix=tar.gz");
        req.Headers.Authorization=new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{id}:{key}")));
        log.LogInformation("Downloading {Edition}",edition);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        var ct=timeout.Token;
        using var response=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
        if (!response.IsSuccessStatusCode)
        {
            log.LogWarning("MaxMind returned HTTP {Status} for {Edition}",(int)response.StatusCode,edition);
            return;
        }
        await using var archive=await response.Content.ReadAsStreamAsync(ct);
        await using var gzip=new GZipStream(archive,CompressionMode.Decompress);
        await using var tar=new TarReader(gzip);
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            while(await tar.GetNextEntryAsync(false,ct) is {} item)
            {
                if(item.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                   || Path.GetFileName(item.Name)!=edition+".mmdb" || item.DataStream==null) continue;
                if(item.Length is <=0 or >536870912) throw new InvalidDataException();
                await using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    await item.DataStream.CopyToAsync(output,ct);
                if(!Valid(tmp,edition)) throw new InvalidDataException();
                File.Move(tmp,path,true);
                log.LogInformation("Installed {Edition} ({Bytes} bytes)",edition,item.Length);
                return;
            }
            throw new InvalidDataException();
        }
        finally {File.Delete(tmp);}
    }
}
#endif

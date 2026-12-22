static class Checks
{
    public static Task Run()
    {
        foreach(var ip in new[]{"127.0.0.1","192.168.1.2","100.64.0.1","::1","::ffff:10.1.2.3","bad","123","ff02::1"})
            if(Address.Normalize(ip)!=null) throw new Exception(ip);
        if(Address.Normalize("::ffff:8.8.8.8")!="8.8.8.8" ||
           Address.Normalize("2606:4700:4700::1111")==null) throw new Exception("normalization");
        var l=new Lru(2);
        l.Put("a","A",20);l.Put("b","B",20);
        if(l.Get<string>("a")!="A") throw new Exception("hit");
        l.Put("c","C",20);
        if(l.Get<string>("b")!=null) throw new Exception("eviction");
        l.Put("a","A",0);
        if(l.Get<string>("a")!=null)throw new Exception("expiration");
        l.Clear();
        if(l.Count!=0) throw new Exception("clear");
        Console.WriteLine("Address and cache checks passed.");
        return Task.CompletedTask;
    }
}

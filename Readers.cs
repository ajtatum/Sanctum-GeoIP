using MaxMind.GeoIP2;
using System.Net;

sealed class Readers : IDisposable
{
    readonly DatabaseReader city,asn;
    public long CityEpoch {get;}
    public long AsnEpoch {get;}
    // On Windows avoid holding a mapped file open across local refreshes.
    static DatabaseReader Open(string path) => OperatingSystem.IsWindows()
        ? new DatabaseReader(path, MaxMind.Db.FileAccessMode.Memory)
        : new DatabaseReader(path);
    public Readers(string c,string a)
    {
        city=Open(c);
        try
        {
            asn=Open(a);
            try
            {
                CityEpoch=new DateTimeOffset(city.Metadata.BuildDate.ToUniversalTime()).ToUnixTimeSeconds();
                AsnEpoch=new DateTimeOffset(asn.Metadata.BuildDate.ToUniversalTime()).ToUnixTimeSeconds();
                ReadCity("1.1.1.1");
                ReadAsn("1.1.1.1");
            }
            catch { asn.Dispose(); throw; }
        }
        catch { city.Dispose(); throw; }
    }
    public Place ReadCity(string ip)
    {
        if (!city.TryCity(IPAddress.Parse(ip),out var c) || c is null) return new();
        return new(true,c.Country.IsoCode,c.Country.Name,c.Continent.Code,
            c.MostSpecificSubdivision.Name,c.City.Name,c.Location.Latitude,c.Location.Longitude,
            c.Location.AccuracyRadius,c.Location.TimeZone);
    }
    public Network ReadAsn(string ip) =>
        asn.TryAsn(IPAddress.Parse(ip),out var a) && a!=null
          ? new(true,a.AutonomousSystemNumber,a.AutonomousSystemOrganization) : new();
    public void Dispose() { city.Dispose(); asn.Dispose(); }
}

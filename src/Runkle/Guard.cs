using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using ModernIIS.Becca;

namespace ModernIIS.Runkle;

/// <summary>Counts what visitors do, to stop those who ask too much or try to break in.</summary>
public sealed class Guard
{
    private const int Tolerance = 20, WrongPasswords = 10;
    private static readonly TimeSpan Memory = TimeSpan.FromMinutes(10), Exile = TimeSpan.FromHours(1);
    // Programs that look for known holes ask for these. No site of this server has them.
    private static readonly string[] Traps = ["/.env", "/.git/", "/.aws/", "/wp-login.php", "/wp-admin", "/xmlrpc.php", "/phpmyadmin", "/cgi-bin/", "/vendor/phpunit", "/boaform", "/.ssh/"];

    private sealed class Count { public long Until; public int Value; }
    private readonly ConcurrentDictionary<(int Site, string Address), Count> _requests = new();
    private readonly ConcurrentDictionary<string, Count> _bad = new();
    private readonly ConcurrentDictionary<string, Count> _wrong = new();
    private readonly ConcurrentDictionary<string, long> _exiled = new();
    private readonly ConcurrentDictionary<int, int> _open = new();
    private readonly ConcurrentDictionary<int, long> _paced = new();
    private long _cleaned;

    public Action<string> Report { get; set; } = _ => { };

    /// <summary>An IPv6 visitor owns a whole network, so that counts as one.</summary>
    private static string Key(string address)
    {
        if (!IPAddress.TryParse(address, out var parsed) || parsed.AddressFamily != AddressFamily.InterNetworkV6) return address;
        var bytes = parsed.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    public bool IsExiled(string address) => !_exiled.IsEmpty && _exiled.TryGetValue(Key(address), out var until) && until > Environment.TickCount64;

    /// <summary>False when this visitor asks more than the limit in a minute.</summary>
    public bool MayAsk(int site, string address, int perMinute) => perMinute == 0 || Raise(_requests, (site, Key(address)), 1, TimeSpan.FromMinutes(1)) <= perMinute;

    /// <summary>True for a visitor who does not stop, long after being refused.</summary>
    public bool IsFlooding(int site, string address, int perMinute) => _requests.TryGetValue((site, Key(address)), out var count) && Volatile.Read(ref count.Value) > Math.Max(perMinute * 3L, 1000);

    private readonly ConcurrentDictionary<(int Site, string Address), int> _visitors = new();

    /// <summary>False when this visitor already has the most requests that are allowed at the same moment.</summary>
    public bool EnterVisitor(int site, string address, int most)
    {
        if (most == 0) return true;
        if (_visitors.AddOrUpdate((site, Key(address)), 1, (_, n) => n + 1) <= most) return true;
        LeaveVisitor(site, address, most);
        return false;
    }

    /// <param name="most">The same as on entering, because the limit can change in between.</param>
    public void LeaveVisitor(int site, string address, int most)
    {
        if (most == 0) return;
        var key = (site, Key(address));
        if (_visitors.AddOrUpdate(key, 0, (_, n) => n - 1) <= 0) _visitors.TryRemove(new KeyValuePair<(int, string), int>(key, 0));
    }

    // Far more than people need. Without it, one address could take the memory of the server with connections that do nothing.
    private const int MaxConnections = 1000;
    private readonly ConcurrentDictionary<string, int> _connections = new();
    private volatile IReadOnlyList<IPNetwork> _trusted = [];
    public void Trust(IReadOnlyList<IPNetwork> proxies) => _trusted = proxies;

    /// <summary>The key to give back when the connection ends, "" for who is never refused, or null when there are too many.</summary>
    public string? Connect(IPAddress? from)
    {
        if (from is null) return "";
        if (from.IsIPv4MappedToIPv6) from = from.MapToIPv4();
        if (IPAddress.IsLoopback(from) || _trusted.Any(n => n.Contains(from))) return "";
        var key = Key(from.ToString());
        if (_connections.AddOrUpdate(key, 1, (_, n) => n + 1) <= MaxConnections) return key;
        Disconnect(key);
        return null;
    }

    public void Disconnect(string key)
    {
        if (key != "" && _connections.AddOrUpdate(key, 0, (_, n) => n - 1) <= 0) _connections.TryRemove(new KeyValuePair<string, int>(key, 0));
    }

    /// <summary>Holds for every site with a password, because guessing would otherwise be a matter of time.</summary>
    public bool MayTryPassword(string address) => !_wrong.TryGetValue(Key(address), out var count) || count.Until < Environment.TickCount64 || Volatile.Read(ref count.Value) < WrongPasswords;

    public void WrongPassword(string address, bool block)
    {
        Raise(_wrong, Key(address), 1, Memory);
        if (block) Suspect(address, 3, "too many wrong passwords");
    }

    /// <summary>Looks at an answer that was not found or refused.</summary>
    public void Failed(string address, string path)
    {
        if (Traps.Any(t => path.StartsWith(t, StringComparison.OrdinalIgnoreCase))) Suspect(address, 7, $"it looked for holes, such as {path}");
    }

    private void Suspect(string address, int points, string why)
    {
        // The computer itself and trusted proxies in front of it must never be shut out.
        if (IPAddress.TryParse(address, out var parsed) && IPAddress.IsLoopback(parsed)) return;
        var key = Key(address);
        if (Raise(_bad, key, points, Memory) < Tolerance) return;
        _bad.TryRemove(key, out _);
        _exiled[key] = Environment.TickCount64 + (long)Exile.TotalMilliseconds;
        Report($"Shut out {key} for an hour: {why}.");
    }

    private static int Raise<T>(ConcurrentDictionary<T, Count> counts, T key, int by, TimeSpan memory) where T : notnull
    {
        var now = Environment.TickCount64;
        var count = counts.GetOrAdd(key, _ => new() { Until = now + (long)memory.TotalMilliseconds });
        lock (count)
        {
            if (count.Until < now) (count.Until, count.Value) = (now + (long)memory.TotalMilliseconds, 0);
            return count.Value += by;
        }
    }

    private readonly ConcurrentDictionary<int, bool> _touched = new();

    public List<int> TakeBusy()
    {
        var busy = _open.Where(o => o.Value > 0).Select(o => o.Key).Union(_touched.Keys).ToList();
        foreach (var site in busy) _touched.TryRemove(site, out _);
        return busy;
    }

    public bool Enter(int site, int most)
    {
        _touched[site] = true;
        if (_open.AddOrUpdate(site, 1, (_, n) => n + 1) <= most || most == 0) return true;
        Leave(site);
        return false;
    }

    public void Leave(int site) => _open.AddOrUpdate(site, 0, (_, n) => n - 1);

    /// <summary>Waits so long that the site as a whole stays below its speed.</summary>
    public Task PaceAsync(int site, int bytes, int kilobytesPerSecond, CancellationToken token)
    {
        var cost = bytes * 1000L / (kilobytesPerSecond * 1024L);
        var now = Environment.TickCount64;
        var free = _paced.AddOrUpdate(site, now + cost, (_, t) => Math.Max(t, now) + cost);
        var wait = free - now;
        return wait > 5 ? Task.Delay(TimeSpan.FromMilliseconds(wait), token) : Task.CompletedTask;
    }

    public void Clean()
    {
        var now = Environment.TickCount64;
        if (now - _cleaned < 60_000) return;
        _cleaned = now;
        foreach (var (key, count) in _requests) if (count.Until < now) _requests.TryRemove(key, out _);
        foreach (var counts in new[] { _bad, _wrong }) foreach (var (key, count) in counts) if (count.Until < now) counts.TryRemove(key, out _);
        foreach (var (key, until) in _exiled) if (until < now) _exiled.TryRemove(key, out _);
    }
}

/// <summary>Counts what is sent, and slows it down when the site has a speed limit.</summary>
public sealed class CountingStream(Stream inner, Guard guard, int site, int kilobytesPerSecond) : Stream
{
    private const int Piece = 16 * 1024;
    public long Sent { get; private set; }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
    {
        Sent += buffer.Length;
        if (kilobytesPerSecond == 0) { await inner.WriteAsync(buffer, token); return; }
        while (buffer.Length > 0)
        {
            var part = buffer[..Math.Min(Piece, buffer.Length)];
            await guard.PaceAsync(site, part.Length, kilobytesPerSecond, token);
            await inner.WriteAsync(part, token);
            buffer = buffer[part.Length..];
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) => WriteAsync(buffer.AsMemory(offset, count), token).AsTask();
    public override Task FlushAsync(CancellationToken token) => inner.FlushAsync(token);
    public override void Flush() => inner.Flush();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
}

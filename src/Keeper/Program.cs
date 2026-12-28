using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Online.Shell;

// Keeps journals for programs on another machine: makes them, adds whole lines, reads them out. It has no request that changes or removes one (SHELL-15).
// Keeper <address, for example http://machine:5600> <folder> <folder with keeper.key>. From that key comes one for each journal, which its program gets as its own keeper.key
if (args.Length != 3) { Console.Error.WriteLine("Keeper <address> <folder> <folder with keeper.key>"); return 2; }
byte[] key; try { key = KeyFile.Read(args[2], "keeper.key")[0]; } catch (InvalidOperationException e) { return Web.Refused(e.Message); }
if (!Directory.Exists(args[1])) return Web.Refused("the folder is not there");
var one = new ConcurrentDictionary<string, Lock>();
var b = WebApplication.CreateSlimBuilder(); b.Logging.ClearProviders().AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Warning);
b.WebHost.ConfigureKestrel(k => { k.AddServerHeader = false; k.Limits.MaxRequestBodySize = 64 * 1024 * 1024; });
var app = b.Build(); app.Urls.Add(args[0]);
app.Use(async (h, next) =>
{
    byte[] shown; try { shown = Convert.FromHexString(h.Request.Headers.Authorization.ToString().Replace("Keeper ", "")); } catch (FormatException) { shown = []; }
    // the key of one journal opens no other: the door cannot write into the books of the till
    if (!CryptographicOperations.FixedTimeEquals(shown, KeeperPlace.KeyOf(key, h.Request.Path.Value!.Split('/')[1]))) h.Response.StatusCode = 401; else await next(h);
});
app.MapGet("/{name}/length", (string name) => In(name, p => Text(p.Length)));
app.MapGet("/{name}/from", (string name, long at, int most) => In(name, p => at < 0 || most < 1 ? Results.StatusCode(400) : p.Read(at, most) is { } bytes ? Results.Bytes(bytes) : Results.StatusCode(416)));
app.MapPost("/{name}/append", async (string name, HttpContext h) => await Lines(h) is { } l ? In(name, p => Text(p.Append(l))) : Results.StatusCode(400));
app.MapPost("/{name}/create", async (string name, HttpContext h) => await Lines(h) is { } l ? In(name, p => { p.Create(l); return Text(l.Length); }, make: true) : Results.StatusCode(400));
await app.StartAsync(); Console.WriteLine($"READY {args[0]} open"); await app.WaitForShutdownAsync(); return 0;

static IResult Text(long n) => Results.Text(n.ToString());
IResult In(string name, Func<FolderPlace, IResult> act, bool make = false)
{
    if (!Regex.IsMatch(name, "^[a-z][a-z0-9-]{0,60}$")) return Results.StatusCode(400);
    var folder = Path.Combine(args[1], name); var place = new FolderPlace(folder);
    lock (one.GetOrAdd(name, _ => new Lock()))
    {
        // "gone" is said only when we can look: a disk that is away for a moment must not shut anybody for good
        if (!Directory.Exists(args[1]) || !make && !Directory.Exists(folder)) return Results.StatusCode(503);
        var there = place.There; return there == make ? Results.StatusCode(make ? 409 : 404) : act(place);
    }
}
// only whole lines, each with its right sum: half a call adds nothing
static async Task<byte[]?> Lines(HttpContext h)
{
    using var m = new MemoryStream(); await h.Request.Body.CopyToAsync(m); var all = m.ToArray(); var text = Encoding.UTF8.GetString(all);
    return text.EndsWith('\n') && text[..^1].Split('\n').All(JournalFile.Whole) ? all : null;
}

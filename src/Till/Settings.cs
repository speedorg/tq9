using Online.Shell;

namespace Online.Till;

public sealed class TillSettings : Settings
{
    public override string Books => "till";
    public override long GateLock => 7_102;
    public string Shop { get; set; } = "";                   // address of the pretend shop
    public double ShopSeconds { get; set; } = 5;             // longer is no answer
    public long MostCoins { get; set; } = 50_000;            // in one purse, with what is being bought
    public long FoundMonth { get; set; } = 300;             // coins that one player finds in a month at most, whatever the door says
    public long LeastOrder { get; set; } = 100;              // coins in one order
    public long MostOrder { get; set; } = 10_000;
    public int WishDays { get; set; } = 14;                  // so long a buyer may give back by himself
    public int MostBacks { get; set; } = 20;                 // paybacks in an hour that nobody here asked for; then a person looks (TILL-10)
    public int RoundMilliseconds { get; set; } = 1000;
    public int ReportSeconds { get; set; } = 60;
    public int CheckSeconds { get; set; } = 3600;
}

/// <summary>One key, one job: the door shows its key to us, staff show theirs, we show ours to the shop (SHELL-10).</summary>
public sealed record TillKeys(byte[] Door, byte[] Staff, byte[] Shop) { public static readonly string[] Names = ["door.key", "staff.key", "shop.key"]; }

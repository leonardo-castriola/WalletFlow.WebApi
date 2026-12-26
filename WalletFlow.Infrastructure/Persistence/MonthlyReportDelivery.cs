namespace WalletFlow.Infrastructure.Persistence;

public static class MonthlyReportDeliveryStatus
{
    public const string Pending = "Pending";
    public const string Sent = "Sent";
    public const string Failed = "Failed";
}

public sealed class MonthlyReportDelivery
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public int Year { get; set; }
    public int Month { get; set; }
    public string Status { get; set; } = MonthlyReportDeliveryStatus.Sent;
    public int AttemptCount { get; set; } = 1;
    public DateTimeOffset? LastAttemptAtUtc { get; set; }
    public DateTimeOffset SentAtUtc { get; set; }
    public string? LastError { get; set; }
}

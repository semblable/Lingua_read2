namespace LinguaReadApi.Models;

public sealed class TermsImportReceipt
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string InputHash { get; set; } = "";
    public string ResultJson { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

using System.ComponentModel.DataAnnotations;

namespace LinguaReadApi.Models;

public class SrsNamedDeck
{
    public int SrsNamedDeckId { get; set; }
    public Guid UserId { get; set; }
    public int LanguageId { get; set; }
    [MaxLength(80)]
    public string Name { get; set; } = string.Empty;
    [MaxLength(80)]
    public string NormalizedName { get; set; } = string.Empty;
}

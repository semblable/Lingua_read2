using System.ComponentModel.DataAnnotations;

namespace LinguaReadApi.Models;

public class SrsSavedSearch
{
    public int SrsSavedSearchId { get; set; }
    public Guid UserId { get; set; }
    public int LanguageId { get; set; }
    public int? DeckId { get; set; }
    [MaxLength(80)]
    public string Name { get; set; } = string.Empty;
    public string FiltersJson { get; set; } = string.Empty;
}

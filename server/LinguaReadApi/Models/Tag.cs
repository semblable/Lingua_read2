using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace LinguaReadApi.Models
{
    public class Tag
    {
        [Key]
        public int TagId { get; set; }

        public Guid UserId { get; set; }

        [Required, StringLength(50)]
        public string NormalizedName { get; set; } = string.Empty;

        [Required]
        [StringLength(50)] // Limit tag length
        public string Name { get; set; } = string.Empty;

        // Navigation property for the many-to-many relationship
        public virtual ICollection<BookTag> BookTags { get; set; } = new List<BookTag>();

        public static string NormalizeName(string? name) => (name ?? string.Empty).Trim().ToLowerInvariant();
    }
}

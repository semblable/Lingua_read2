using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LinguaReadApi.Models
{
    public class SrsBulkOperation
    {
        [Key]
        public int SrsBulkOperationId { get; set; }

        [Required]
        [ForeignKey("User")]
        public Guid UserId { get; set; }

        [Required]
        [ForeignKey("Language")]
        public int LanguageId { get; set; }

        [Required]
        [StringLength(64)]
        public string OperationId { get; set; } = string.Empty;

        [Required]
        [StringLength(32)]
        public string Action { get; set; } = string.Empty;

        public string? TagPayload { get; set; }
        public int? DestinationDeckId { get; set; }

        public int RequestedCount { get; set; }

        public int AffectedCount { get; set; }

        public int SkippedCount { get; set; }

        public string? SkippedSummaryJson { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? UndoneAt { get; set; }

        public int? UndoneCount { get; set; }

        public string? UndoConflictsJson { get; set; }

        public virtual User User { get; set; } = null!;
        public virtual Language Language { get; set; } = null!;
        public virtual ICollection<SrsBulkOperationItem> Items { get; set; } = new List<SrsBulkOperationItem>();
    }

    public class SrsBulkOperationItem
    {
        [Key]
        public int SrsBulkOperationItemId { get; set; }

        [Required]
        [ForeignKey("BulkOperation")]
        public int SrsBulkOperationId { get; set; }

        // Intentionally not a foreign key to SrsCardReview so deleting a word/card
        // leaves the audit record intact and Undo can report a conflict cleanly.
        public int SrsCardReviewId { get; set; }

        [Required]
        [StringLength(100)]
        public string Term { get; set; } = string.Empty;

        public int RevisionBefore { get; set; }

        public int RevisionAfter { get; set; }
        public int? BeforeNamedDeckId { get; set; }
        public int? AfterNamedDeckId { get; set; }

        public string? BeforeTags { get; set; }

        public string? AfterTags { get; set; }

        public bool BeforeIsSuspended { get; set; }

        public bool AfterIsSuspended { get; set; }

        [StringLength(16)]
        public string? BeforeSuspendReason { get; set; }

        [StringLength(16)]
        public string? AfterSuspendReason { get; set; }

        public virtual SrsBulkOperation BulkOperation { get; set; } = null!;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Utilities;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Services.Srs
{
    /// <summary>
    /// Builds FSRS memory state (stability, difficulty, lapses) for cards reviewed under
    /// the old SM-2 scheduler by replaying their review logs, and fills in the log
    /// columns that SM-2 never wrote (kind, resulting interval, prior memory state).
    /// </summary>
    public static class SrsMemoryStateInitializer
    {
        /// <summary>
        /// Rough memory state for a reviewed card with no usable history. With retention 0.9
        /// an FSRS interval equals stability, so the scheduled interval stands in for it;
        /// difficulty starts mid-scale.
        /// </summary>
        public static (double Stability, double Difficulty) EstimateWithoutHistory(int intervalDays) =>
            (Math.Max(intervalDays, 1), 5.0);

        /// <param name="HasGraduated">Whether the history shows the card in review at some point.</param>
        public sealed record ReplayResult(double Stability, double Difficulty, int Lapses, int Reviews, bool HasGraduated);

        /// <summary>
        /// Replays <paramref name="logs"/> (any order; sorted here) through the FSRS memory
        /// model and fills each log's Kind, NewInterval, OldStability, OldDifficulty and
        /// OldLapses. <paramref name="currentInterval"/> is the card's interval now, which is
        /// what the newest log produced. Returns null when there are no logs.
        /// Elapsed days are counted between UTC calendar days: historical reviews carry no
        /// time zone, and the error is at most one day at a boundary.
        /// SM-2 only marked a card graduated when it left the learning steps, so a card that
        /// went straight to review and later lapsed was logged as a plain learning card; once
        /// a log shows the card in review, later learning reviews are treated as relearning.
        /// </summary>
        public static ReplayResult? Replay(IEnumerable<SrsReviewLog> logs, int currentInterval, FsrsAlgorithm fsrs)
        {
            var ordered = logs.OrderBy(l => l.ReviewedAt).ThenBy(l => l.SrsReviewLogId).ToList();
            if (ordered.Count == 0) return null;

            double? stability = null;
            double? difficulty = null;
            int lapses = 0;
            bool graduated = false;
            DateTime? previous = null;

            for (int i = 0; i < ordered.Count; i++)
            {
                var log = ordered[i];
                var before = SrsCardStates.Derive(log.OldIsLearning, log.OldHasEverGraduated || graduated, log.OldLastReviewedAt);
                graduated |= before is SrsCardState.Review or SrsCardState.Relearning;
                var rating = FsrsAlgorithm.RatingFromGrade(Math.Clamp(log.Grade, 0, 3));

                if (!log.IsImported)
                {
                    if (log.Kind != (int)SrsReviewKind.Reading)
                    {
                        log.Kind = (int)(before switch
                        {
                            SrsCardState.Review => SrsReviewKind.Review,
                            SrsCardState.Relearning => SrsReviewKind.Relearn,
                            _ => SrsReviewKind.Learn,
                        });
                    }
                    log.OldStability = stability;
                    log.OldDifficulty = difficulty;
                    log.OldLapses = lapses;
                    log.NewInterval = i + 1 < ordered.Count ? ordered[i + 1].OldInterval : currentInterval;
                }

                if (stability is not { } s || difficulty is not { } d)
                {
                    stability = fsrs.InitialStability(rating);
                    difficulty = fsrs.InitialDifficulty(rating);
                }
                else
                {
                    var last = previous ?? log.OldLastReviewedAt ?? log.ReviewedAt;
                    var elapsed = Math.Max(0, SrsDay.DaysBetween(last, log.ReviewedAt, 0, 0));
                    stability = elapsed < 1
                        ? fsrs.ShortTermStability(s, rating)
                        : fsrs.NextStability(d, s, fsrs.Retrievability(elapsed, s), rating);
                    difficulty = fsrs.NextDifficulty(d, rating);
                }

                // Under FSRS only Again forgets a graduated card. (SM-2 also lapsed on Hard.)
                if (before == SrsCardState.Review && rating == FsrsRating.Again)
                    lapses++;

                previous = log.ReviewedAt;
            }

            return new ReplayResult(stability!.Value, difficulty!.Value, lapses, ordered.Count, graduated);
        }

        /// <summary>
        /// Gives <paramref name="card"/> FSRS memory state if it has been reviewed but has
        /// none yet: replays its tracked logs, or estimates from the SM-2 fields when it has
        /// no logs. Does not save. Returns true if anything changed.
        /// </summary>
        public static async Task<bool> EnsureAsync(
            AppDbContext db, SrsCardReview card, FsrsAlgorithm fsrs, CancellationToken cancellationToken = default)
        {
            if (!NeedsState(card)) return false;

            var logs = await db.SrsReviewLogs
                .Where(l => l.SrsCardReviewId == card.SrsCardReviewId)
                .ToListAsync(cancellationToken);
            return Ensure(card, logs, fsrs);
        }

        /// <summary>
        /// <see cref="EnsureAsync"/> with the card's logs already loaded (all of them), for
        /// callers converting many cards at once. Does not save.
        /// </summary>
        public static bool Ensure(SrsCardReview card, IEnumerable<SrsReviewLog> logs, FsrsAlgorithm fsrs)
        {
            if (!NeedsState(card)) return false;

            var replay = Replay(logs, card.Interval, fsrs);
            if (replay != null)
            {
                card.Stability = replay.Stability;
                card.Difficulty = replay.Difficulty;
                card.Lapses = replay.Lapses;
                card.Repetitions = replay.Reviews;
                // A card SM-2 sent back to learning after it had been in review is relearning.
                if (replay.HasGraduated) card.HasEverGraduated = true;
            }
            else
            {
                (var stability, var difficulty) = EstimateWithoutHistory(card.Interval);
                card.Stability = stability;
                card.Difficulty = difficulty;
            }
            return true;
        }

        private static bool NeedsState(SrsCardReview card) =>
            card.LastReviewedAt != null && (card.Stability == null || card.Difficulty == null);
    }
}

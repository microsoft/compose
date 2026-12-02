////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_dashboard_cache.cs
//
//  Abstract:
//      Shared transform-dashboard weighted least-recently-used cache.
//

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Compose.Transforms
{
    /// <summary>
    /// Per-key synchronized cache bounded by caller-supplied entry weights.
    /// </summary>
    internal sealed class BoundedWeightedCache<TKey, TValue>
        where TKey : notnull
        where TValue : class
    {
        /// <summary>
        /// Guards cache state.
        /// </summary>
        private readonly Lock syncRoot = new();

        /// <summary>
        /// Cache slots keyed by identity.
        /// </summary>
        private readonly Dictionary<TKey, Slot> slots;

        /// <summary>
        /// Supplies the current weight budget.
        /// </summary>
        private readonly Func<long> budget;

        /// <summary>
        /// Orders keys for deterministic eviction.
        /// </summary>
        private readonly IComparer<TKey> keyComparer;

        /// <summary>
        /// Monotonic recency sequence.
        /// </summary>
        private long accessSequence;

        /// <summary>
        /// Total retained entry weight.
        /// </summary>
        private long totalWeight;

        /// <summary>
        /// Creates one weighted cache with deterministic eviction ordering.
        /// </summary>
        internal BoundedWeightedCache(
            Func<long> budget,
            IEqualityComparer<TKey> equalityComparer,
            IComparer<TKey> keyComparer)
        {
            this.budget = budget ?? throw new ArgumentNullException(nameof(budget));
            this.keyComparer = keyComparer ?? throw new ArgumentNullException(nameof(keyComparer));
            slots = new Dictionary<TKey, Slot>(equalityComparer);
        }

        /// <summary>
        /// Gets or creates the synchronization slot for one key.
        /// </summary>
        internal Slot GetOrCreateSlot(TKey key)
        {
            lock (syncRoot) {
                if (slots.TryGetValue(key, out var existing)) {
                    existing.LastAccess = ++accessSequence;
                    return existing;
                }
                var created = new Slot {
                    LastAccess = ++accessSequence
                };
                slots.Add(key, created);
                return created;
            }
        }

        /// <summary>
        /// Tries to retrieve one retained synchronization slot.
        /// </summary>
        internal bool TryGetSlot(TKey key, out Slot slot)
        {
            lock (syncRoot) {
                return slots.TryGetValue(key, out slot);
            }
        }

        /// <summary>
        /// Marks one retained slot as recently used.
        /// </summary>
        internal void Touch(TKey key, Slot slot)
        {
            lock (syncRoot) {
                if (slots.TryGetValue(key, out var retained)
                    && ReferenceEquals(retained, slot)) {
                    slot.LastAccess = ++accessSequence;
                }
            }
        }

        /// <summary>
        /// Stores one weighted value and evicts least-recently-used values to budget.
        /// </summary>
        internal void Set(TKey key, Slot slot, TValue value, long weight)
        {
            ArgumentNullException.ThrowIfNull(value);
            ArgumentOutOfRangeException.ThrowIfNegative(weight);
            lock (slot.SyncRoot) {
                lock (syncRoot) {
                    if (!slots.TryGetValue(key, out var retained)
                        || !ReferenceEquals(retained, slot)) {
                        return;
                    }
                    totalWeight -= slot.Weight;
                    slot.Value = null;
                    slot.Weight = 0;
                    var currentBudget = Math.Max(0, budget());
                    if (weight > currentBudget) {
                        slots.Remove(key);
                        return;
                    }
                    slot.Value = value;
                    slot.Weight = weight;
                    slot.LastAccess = ++accessSequence;
                    totalWeight += weight;
                    while (totalWeight > currentBudget) {
                        var oldest = FindOldestValue()
                            ?? throw new InvalidOperationException(
                                "Weighted cache exceeds its budget without a retained value.");
                        totalWeight -= oldest.Value.Weight;
                        slots.Remove(oldest.Key);
                    }
                }
            }
        }

        /// <summary>
        /// Finds the least-recently-used retained value with deterministic key tie-breaking.
        /// </summary>
        /// <returns>The oldest retained value, or <see langword="null"/> when the cache has no values.</returns>
        private KeyValuePair<TKey, Slot>? FindOldestValue()
        {
            KeyValuePair<TKey, Slot>? oldest = null;
            foreach (var candidate in slots) {
                if (candidate.Value.Value is null) continue;
                if (oldest is null
                    || candidate.Value.LastAccess < oldest.Value.Value.LastAccess
                    || (candidate.Value.LastAccess == oldest.Value.Value.LastAccess
                        && keyComparer.Compare(candidate.Key, oldest.Value.Key) < 0)) {
                    oldest = candidate;
                }
            }
            return oldest;
        }

        /// <summary>
        /// Removes one value while retaining its per-key synchronization slot.
        /// </summary>
        internal void Remove(TKey key, Slot slot)
        {
            lock (slot.SyncRoot) {
                lock (syncRoot) {
                    if (!slots.TryGetValue(key, out var retained)
                        || !ReferenceEquals(retained, slot)) {
                        return;
                    }
                    totalWeight -= slot.Weight;
                    slot.Value = null;
                    slot.Weight = 0;
                }
            }
        }

        /// <summary>
        /// Clears all retained slots and values.
        /// </summary>
        internal void Clear()
        {
            lock (syncRoot) {
                slots.Clear();
                accessSequence = 0;
                totalWeight = 0;
            }
        }

        /// <summary>
        /// Returns current weighted cache diagnostics.
        /// </summary>
        internal BoundedWeightedCacheStatistics GetStatistics()
        {
            lock (syncRoot) {
                return new BoundedWeightedCacheStatistics(
                    slots.Values.Count(slot => slot.Value is not null),
                    totalWeight,
                    Math.Max(0, budget()));
            }
        }

        /// <summary>
        /// Stable per-key synchronization and value slot.
        /// </summary>
        internal sealed class Slot
        {
            internal object SyncRoot { get; } = new();
            internal TValue Value { get; set; }
            internal long Weight { get; set; }
            internal long LastAccess { get; set; }
        }
    }

    /// <summary>
    /// Current weighted cache entry count, weight, and budget.
    /// </summary>
    internal sealed record BoundedWeightedCacheStatistics(
        int EntryCount,
        long TotalWeight,
        long Budget);
}

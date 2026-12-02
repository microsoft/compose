////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      transform_dashboard_events.cs
//
//  Abstract:
//      Event page, facet, and invalidation read models for the Compose dashboard.
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Compose.Agents;
using Compose.Utils;

namespace Compose.Transforms
{
    /// <summary>
    /// Event page returned by the dashboard event resource.
    /// </summary>
    internal sealed record TransformDashboardEventPage
    {
        /// <summary>
        /// Resource discriminator serialized in the dashboard response.
        /// </summary>
        public string Operation { get; init; } = "events";

        /// <summary>
        /// Stable identifier of the selected transform.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Display name of the selected transform.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Highest durable event sequence included in the snapshot.
        /// </summary>
        public long LastEventSequence { get; init; }

        /// <summary>
        /// Durable events included in this bounded page.
        /// </summary>
        public IReadOnlyList<TransformEvent> Events { get; init; } = [];

        /// <summary>
        /// Whether older matching events are available.
        /// </summary>
        public bool HasOlder { get; init; }

        /// <summary>
        /// Whether newer matching events are available.
        /// </summary>
        public bool HasNewer { get; init; }

        /// <summary>
        /// Total number of events matching the current filters.
        /// </summary>
        public long TotalCount { get; init; }

        /// <summary>
        /// One-based index of the current event page.
        /// </summary>
        public int PageIndex { get; init; }
    }

    /// <summary>
    /// Validated content artifact path exposed to the machine-local dashboard.
    /// </summary>
    internal sealed record TransformDashboardContentArtifact(
        string RelativePath,
        string AbsolutePath);

    /// <summary>
    /// Complete text loaded lazily for one validated dashboard content artifact.
    /// </summary>
    internal sealed record TransformDashboardContentArtifactText(
        string RelativePath,
        string Content);

    /// <summary>
    /// Complete text loaded lazily from one validated tool path.
    /// </summary>
    internal sealed record TransformDashboardToolPathText(
        string Path,
        string Content);

    /// <summary>
    /// Latest transform-wide event insights returned independently from timeline rows.
    /// </summary>
    internal sealed record TransformDashboardEventInsights
    {
        /// <summary>
        /// Resource discriminator serialized in the dashboard response.
        /// </summary>
        public string Operation { get; init; } = "event-insights";

        /// <summary>
        /// Stable identifier of the selected transform.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Display name of the selected transform.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Highest durable event sequence included in the snapshot.
        /// </summary>
        public long LastEventSequence { get; init; }

        /// <summary>
        /// Latest transform iteration insights loaded independently of page filters.
        /// </summary>
        public TransformEventInsights Insights { get; init; }
    }

    /// <summary>
    /// One event facet value and count.
    /// </summary>
    /// <param name="Value">Normalized facet value.</param>
    /// <param name="Count">Number of matching durable events.</param>
    internal sealed record TransformDashboardEventFacet(string Value, long Count);

    /// <summary>
    /// Facets available for the transform event page.
    /// </summary>
    internal sealed record TransformDashboardEventFacets
    {
        /// <summary>
        /// Resource discriminator serialized in the dashboard response.
        /// </summary>
        public string Operation { get; init; } = "event-facets";

        /// <summary>
        /// Stable identifier of the selected transform.
        /// </summary>
        public string TransformId { get; init; }

        /// <summary>
        /// Display name of the selected transform.
        /// </summary>
        public string TransformName { get; init; }

        /// <summary>
        /// Highest durable event sequence included in the snapshot.
        /// </summary>
        public long LastEventSequence { get; init; }

        /// <summary>
        /// Available target facet values.
        /// </summary>
        public IReadOnlyList<TransformDashboardEventFacet> Targets { get; init; } = [];

        /// <summary>
        /// Available event severity facets.
        /// </summary>
        public IReadOnlyList<TransformDashboardEventFacet> Severities { get; init; } = [];

        /// <summary>
        /// Available event kind facets.
        /// </summary>
        public IReadOnlyList<TransformDashboardEventFacet> Kinds { get; init; } = [];

        /// <summary>
        /// Available event category facets.
        /// </summary>
        public IReadOnlyList<TransformDashboardEventFacet> Categories { get; init; } = [];

        /// <summary>
        /// Total number of durable events in the transform.
        /// </summary>
        public long TotalCount { get; init; }

        /// <summary>
        /// Number of target values omitted by the facet limit.
        /// </summary>
        public long TargetOtherCount { get; init; }

        /// <summary>
        /// Number of severity values omitted by the facet limit.
        /// </summary>
        public long SeverityOtherCount { get; init; }

        /// <summary>
        /// Number of kind values omitted by the facet limit.
        /// </summary>
        public long KindOtherCount { get; init; }

        /// <summary>
        /// Number of category values omitted by the facet limit.
        /// </summary>
        public long CategoryOtherCount { get; init; }

        /// <summary>
        /// Whether additional target facet values were omitted.
        /// </summary>
        public bool TargetsTruncated => TargetOtherCount > 0;

        /// <summary>
        /// Whether additional severity facet values were omitted.
        /// </summary>
        public bool SeveritiesTruncated => SeverityOtherCount > 0;

        /// <summary>
        /// Whether additional kind facet values were omitted.
        /// </summary>
        public bool KindsTruncated => KindOtherCount > 0;

        /// <summary>
        /// Whether additional category facet values were omitted.
        /// </summary>
        public bool CategoriesTruncated => CategoryOtherCount > 0;
    }

    /// <summary>
    /// Compact notification that invalidates dashboard resources.
    /// </summary>
    internal sealed record TransformDashboardInvalidation
    {
        /// <summary>
        /// Durable sequence that clients must advance through.
        /// </summary>
        public long Sequence { get; init; }

        /// <summary>
        /// Evidence or event kind represented by the row.
        /// </summary>
        public string Kind { get; init; }

        /// <summary>
        /// Stable identifier of the owning target.
        /// </summary>
        public string TargetId { get; init; }

        /// <summary>
        /// UTC time of the invalidating activity.
        /// </summary>
        public DateTimeOffset Timestamp { get; init; }

        /// <summary>
        /// Dashboard resources made stale by the activity.
        /// </summary>
        public IReadOnlyList<string> Resources { get; init; } = [];

        /// <summary>
        /// Source iteration owning an invalidated review decision revision.
        /// </summary>
        public long? ReviewSourceIterationId { get; init; }

        /// <summary>
        /// Invalidated review decision revision.
        /// </summary>
        public long? ReviewDecisionRevision { get; init; }
    }

    /// <summary>
    /// Internal event row used to construct compact invalidations.
    /// </summary>
    /// <param name="Sequence">Durable event sequence.</param>
    /// <param name="Kind">Durable event kind.</param>
    /// <param name="Category">Normalized event category.</param>
    /// <param name="IterationId">Owning iteration, when present.</param>
    /// <param name="TargetId">Owning target, when present.</param>
    /// <param name="Timestamp">UTC event timestamp.</param>
    internal sealed record TransformDashboardInvalidationSource(
        long Sequence,
        string Kind,
        string Category,
        long? IterationId,
        string TargetId,
        DateTimeOffset Timestamp);

    /// <summary>
    /// Atomic durable-event and separately committed projection invalidation state.
    /// </summary>
    /// <param name="Invalidations">Durable invalidations after the requested cursor.</param>
    /// <param name="ProjectionSequence">Sequence covered by the insight projection.</param>
    /// <param name="ProjectionRevision">Revision used to detect same-sequence projection updates.</param>
    /// <param name="ReviewSourceIterationId">Source iteration owning the current review decisions.</param>
    /// <param name="ReviewDecisionRevision">Current review decision revision.</param>
    internal sealed record TransformDashboardInvalidationRead(
        IReadOnlyList<TransformDashboardInvalidation> Invalidations,
        long ProjectionSequence,
        long ProjectionRevision,
        long ReviewSourceIterationId,
        long ReviewDecisionRevision)
    {
        /// <summary>
        /// Monotonic token used internally to detect review decision updates across source iterations.
        /// </summary>
        internal long ReviewDecisionToken => checked(
            Math.Max(0, ReviewSourceIterationId) * (1L << 32)
            + Math.Max(0, ReviewDecisionRevision));
    }

    /// <summary>
    /// Owns one cross-process database watcher and bounded invalidation reader per transform.
    /// </summary>
    internal sealed class TransformDashboardEventWatchHub : IDisposable
    {
        /// <summary>
        /// Default maximum number of pending invalidations per subscriber.
        /// </summary>
        private const int SubscriberCapacity = 512;

        /// <summary>
        /// Maximum rows read during one watcher catch-up pass.
        /// </summary>
        private const int CatchUpLimit = 250;

        /// <summary>
        /// Shared watcher state keyed by database path and transform identifier.
        /// </summary>
        private readonly Dictionary<string, WatchState> states = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Synchronizes watcher creation, subscription, and disposal.
        /// </summary>
        private readonly Lock gate = new();

        /// <summary>
        /// Delay used to coalesce database activity signals.
        /// </summary>
        private readonly TimeSpan debounce;

        /// <summary>
        /// Whether committed events may wake the watcher without filesystem activity.
        /// </summary>
        private readonly bool useInProcessNotifications;

        /// <summary>
        /// Maximum pending invalidations retained for each subscriber.
        /// </summary>
        private readonly int subscriberCapacity;

        /// <summary>
        /// Whether the hub has released all watcher state.
        /// </summary>
        private bool disposed;

        /// <summary>
        /// Initializes a watcher hub. Tests may disable same-process signals to exercise OS file notifications.
        /// </summary>
        internal TransformDashboardEventWatchHub(
            TimeSpan? debounce = null,
            bool useInProcessNotifications = true,
            int subscriberCapacity = SubscriberCapacity)
        {
            this.debounce = debounce ?? TransformDatabaseActivityWatcher.DefaultDebounce;
            this.useInProcessNotifications = useInProcessNotifications;
            this.subscriberCapacity = Math.Max(1, subscriberCapacity);
        }

        /// <summary>
        /// Number of active per-transform watcher states.
        /// </summary>
        internal int StateCount
        {
            get
            {
                lock (gate) {
                    return states.Count;
                }
            }
        }

        /// <summary>
        /// Subscribes before client catch-up so database activity cannot be lost between reads.
        /// </summary>
        internal Subscription Subscribe(
            string transformId,
            string databasePath,
            long afterSequence,
            Func<long, int, TransformDashboardInvalidationRead> read)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transformId, nameof(transformId));
            ArgumentException.ThrowIfNullOrWhiteSpace(databasePath, nameof(databasePath));
            ArgumentNullException.ThrowIfNull(read, nameof(read));
            var normalizedPath = Path.GetFullPath(databasePath);
            var key = string.Join('\u001f', normalizedPath, transformId);
            lock (gate) {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (!states.TryGetValue(key, out var state)) {
                    state = new WatchState(
                        transformId,
                        normalizedPath,
                        Math.Max(0, afterSequence),
                        read,
                        debounce,
                        useInProcessNotifications,
                        subscriberCapacity);
                    states.Add(key, state);
                }
                var (Id, Reader) = state.AddSubscriber(afterSequence);
                return new Subscription(this, key, state, Id, Reader);
            }
        }

        /// <summary>
        /// Subscribes with an event-only reader for focused watcher tests.
        /// </summary>
        internal Subscription SubscribeEvents(
            string transformId,
            string databasePath,
            long afterSequence,
            Func<long, int, IReadOnlyList<TransformDashboardInvalidation>> read) =>
            Subscribe(
                transformId,
                databasePath,
                afterSequence,
                (sequence, limit) => new TransformDashboardInvalidationRead(read(sequence, limit), 0, 0, 0, 0));

        /// <summary>
        /// Gets watcher diagnostics used by behavioral regression tests.
        /// </summary>
        internal TransformDashboardEventWatchDiagnostics GetDiagnostics(string transformId)
        {
            lock (gate) {
                var state = states.Values.SingleOrDefault(candidate =>
                    string.Equals(candidate.TransformId, transformId, StringComparison.OrdinalIgnoreCase));
                return state?.GetDiagnostics() ?? new TransformDashboardEventWatchDiagnostics(0, 0, 0, 0);
            }
        }

        /// <summary>
        /// Forces an activity wake for deterministic duplicate-filtering tests.
        /// </summary>
        internal void WakeForTest(string transformId)
        {
            lock (gate) {
                states.Values.Single(state =>
                    string.Equals(state.TransformId, transformId, StringComparison.OrdinalIgnoreCase)).Signal();
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            List<WatchState> dispose;
            lock (gate) {
                if (disposed) return;
                disposed = true;
                dispose = [.. states.Values];
                states.Clear();
            }
            foreach (var state in dispose) {
                state.Dispose();
            }
        }

        /// <summary>
        /// Releases one subscriber and tears down the transform watcher after the final subscriber.
        /// </summary>
        private void Release(string key, WatchState state, Guid subscriberId)
        {
            var dispose = false;
            lock (gate) {
                state.RemoveSubscriber(subscriberId);
                if (state.SubscriberCount == 0
                    && states.TryGetValue(key, out var current)
                    && ReferenceEquals(current, state)) {
                    states.Remove(key);
                    dispose = true;
                }
            }
            if (dispose) {
                state.Dispose();
            }
        }

        /// <summary>
        /// One client subscription to a shared transform watcher.
        /// </summary>
        internal sealed class Subscription : IDisposable
        {
            /// <summary>
            /// Hub that owns the shared watcher.
            /// </summary>
            private readonly TransformDashboardEventWatchHub owner;

            /// <summary>
            /// Stable key of the shared watcher state.
            /// </summary>
            private readonly string key;

            /// <summary>
            /// Shared watcher state serving this subscription.
            /// </summary>
            private readonly WatchState state;

            /// <summary>
            /// Unique subscriber identity within the watcher.
            /// </summary>
            private readonly Guid subscriberId;

            /// <summary>
            /// Atomic disposal marker.
            /// </summary>
            private int disposed;

            /// <summary>
            /// Creates a subscription that releases its shared watcher membership on disposal.
            /// </summary>
            internal Subscription(
                TransformDashboardEventWatchHub owner,
                string key,
                WatchState state,
                Guid subscriberId,
                ChannelReader<TransformDashboardInvalidation> reader)
            {
                this.owner = owner;
                this.key = key;
                this.state = state;
                this.subscriberId = subscriberId;
                Reader = reader;
            }

            /// <summary>
            /// Reader for notifications owned by this subscription.
            /// </summary>
            internal ChannelReader<TransformDashboardInvalidation> Reader { get; }

            /// <inheritdoc />
            public void Dispose()
            {
                if (Interlocked.Exchange(ref disposed, 1) != 0) return;
                owner.Release(key, state, subscriberId);
            }
        }

        /// <summary>
        /// Per-transform OS watcher, reader loop, and subscriber fan-out.
        /// </summary>
        internal sealed class WatchState : IDisposable
        {
            /// <summary>
            /// Buffers one client's catch-up and live invalidations in sequence order.
            /// </summary>
            private sealed class Subscriber
            {
                /// <summary>
                /// Synchronizes catch-up state and channel writes.
                /// </summary>
                private readonly Lock gate = new();

                /// <summary>
                /// Live invalidations retained until durable catch-up completes.
                /// </summary>
                private readonly SortedDictionary<long, TransformDashboardInvalidation> pendingLive = [];

                /// <summary>
                /// Last invalidation delivered, retained for same-sequence merging.
                /// </summary>
                private TransformDashboardInvalidation lastDelivered;

                /// <summary>
                /// Highest sequence accepted by this subscriber.
                /// </summary>
                private long cursor;

                /// <summary>
                /// Whether durable catch-up must complete before live delivery.
                /// </summary>
                private bool catchingUp = true;

                /// <summary>
                /// Creates a subscriber positioned after its last confirmed sequence.
                /// </summary>
                internal Subscriber(long afterSequence, int capacity)
                {
                    cursor = Math.Max(0, afterSequence);
                    Channel = System.Threading.Channels.Channel.CreateBounded<TransformDashboardInvalidation>(
                        new BoundedChannelOptions(capacity) {
                            SingleReader = true,
                            SingleWriter = false,
                            FullMode = BoundedChannelFullMode.Wait
                        });
                }

                /// <summary>
                /// Bounded delivery channel owned by this subscriber.
                /// </summary>
                internal Channel<TransformDashboardInvalidation> Channel { get; }

                /// <summary>
                /// Delivers a durable catch-up invalidation and advances the subscriber cursor.
                /// </summary>
                internal bool TryWriteCatchUp(TransformDashboardInvalidation invalidation)
                {
                    lock (gate) {
                        if (invalidation.Sequence < cursor) return true;
                        if (!TryEnqueueLocked(invalidation)) return false;
                        cursor = Math.Max(cursor, invalidation.Sequence);
                        lastDelivered = invalidation;
                        return true;
                    }
                }

                /// <summary>
                /// Buffers live activity during catch-up or delivers it immediately afterward.
                /// </summary>
                internal bool BufferOrWriteLive(TransformDashboardInvalidation invalidation)
                {
                    lock (gate) {
                        if (invalidation.Sequence < cursor) return true;
                        if (catchingUp) {
                            pendingLive[invalidation.Sequence] = pendingLive.TryGetValue(invalidation.Sequence, out var pending)
                                ? TransformService.MergeInvalidations(pending, invalidation)
                                : invalidation;
                            return true;
                        }
                        var delivery = invalidation.Sequence == cursor && lastDelivered is not null
                            ? TransformService.MergeInvalidations(lastDelivered, invalidation)
                            : invalidation;
                        if (TransformService.InvalidationsEqual(delivery, lastDelivered)) return true;
                        if (!TryEnqueueLocked(delivery)) return false;
                        cursor = Math.Max(cursor, delivery.Sequence);
                        lastDelivered = delivery;
                        return true;
                    }
                }

                /// <summary>
                /// Flushes live invalidations that arrived while durable catch-up was running.
                /// </summary>
                internal bool FinishCatchUp()
                {
                    lock (gate) {
                        catchingUp = false;
                        foreach (var invalidation in pendingLive.Values.Where(item => item.Sequence >= cursor)) {
                            var delivery = invalidation.Sequence == cursor && lastDelivered is not null
                                ? TransformService.MergeInvalidations(lastDelivered, invalidation)
                                : invalidation;
                            if (TransformService.InvalidationsEqual(delivery, lastDelivered)) continue;
                            if (!TryEnqueueLocked(delivery)) return false;
                            cursor = Math.Max(cursor, delivery.Sequence);
                            lastDelivered = delivery;
                        }
                        pendingLive.Clear();
                        return true;
                    }
                }

                /// <summary>
                /// Attempts a non-blocking write while the subscriber lock is held.
                /// </summary>
                private bool TryEnqueueLocked(TransformDashboardInvalidation invalidation)
                {
                    return Channel.Writer.TryWrite(invalidation);
                }
            }

            /// <summary>
            /// Absolute path of the watched transform database.
            /// </summary>
            private readonly string databasePath;

            /// <summary>
            /// Reads durable invalidations after a supplied sequence.
            /// </summary>
            private readonly Func<long, int, TransformDashboardInvalidationRead> read;

            /// <summary>
            /// Delay used to coalesce repeated wake signals.
            /// </summary>
            private readonly TimeSpan debounce;

            /// <summary>
            /// Active clients receiving invalidations from this watcher.
            /// </summary>
            private readonly ConcurrentDictionary<Guid, Subscriber> subscribers = new();

            /// <summary>
            /// Coalescing channel that wakes the durable reader loop.
            /// </summary>
            private readonly Channel<bool> wakeups = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropWrite
            });
            /// <summary>
            /// Cancels watcher and subscriber background work.
            /// </summary>
            private readonly CancellationTokenSource cancellation = new();

            /// <summary>
            /// Synchronizes filesystem watcher replacement and disposal.
            /// </summary>
            private readonly Lock watcherGate = new();

            /// <summary>
            /// Optional same-process event notification subscription.
            /// </summary>
            private readonly TransformEventNotifications.Subscription notification;

            /// <summary>
            /// Current filesystem watcher for database activity.
            /// </summary>
            private TransformDatabaseActivityWatcher watcher;

            /// <summary>
            /// Highest durable event sequence observed by the shared watcher.
            /// </summary>
            private long lastSequence;

            /// <summary>
            /// Highest separately committed projection revision observed.
            /// </summary>
            private long lastProjectionRevision;

            /// <summary>
            /// Highest review decision token observed.
            /// </summary>
            private long lastReviewDecisionToken;

            /// <summary>
            /// Number of durable catch-up reads performed.
            /// </summary>
            private int readCount;

            /// <summary>
            /// Number of filesystem watcher instances created.
            /// </summary>
            private int watcherGeneration;

            /// <summary>
            /// Atomic disposal marker.
            /// </summary>
            private int disposed;

            /// <summary>
            /// Starts one shared watcher and durable catch-up loop for a transform.
            /// </summary>
            internal WatchState(
                string transformId,
                string databasePath,
                long afterSequence,
                Func<long, int, TransformDashboardInvalidationRead> read,
                TimeSpan debounce,
                bool useInProcessNotifications,
                int subscriberCapacity)
            {
                TransformId = transformId;
                this.databasePath = databasePath;
                this.read = read;
                this.debounce = debounce;
                SubscriberCapacity = subscriberCapacity;
                lastSequence = afterSequence;
                TryCreateWatcher();
                if (useInProcessNotifications) {
                    notification = TransformEventNotifications.Subscribe(transformId);
                    _ = PumpNotificationsAsync();
                }
                _ = RunAsync();
                Signal();
            }

            /// <summary>
            /// Stable identifier of the watched transform.
            /// </summary>
            internal string TransformId { get; }

            /// <summary>
            /// Maximum queued invalidations per subscriber.
            /// </summary>
            private int SubscriberCapacity { get; }

            /// <summary>
            /// Number of clients sharing this watcher.
            /// </summary>
            internal int SubscriberCount => subscribers.Count;

            internal (Guid Id, ChannelReader<TransformDashboardInvalidation> Reader) AddSubscriber(long afterSequence)
            {
                var id = Guid.NewGuid();
                var subscriber = new Subscriber(afterSequence, SubscriberCapacity);
                subscribers[id] = subscriber;
                _ = CatchUpSubscriberAsync(id, subscriber, afterSequence);
                Signal();
                return (id, subscriber.Channel.Reader);
            }

            /// <summary>
            /// Removes a client and completes its invalidation channel.
            /// </summary>
            internal void RemoveSubscriber(Guid subscriberId)
            {
                if (subscribers.TryRemove(subscriberId, out var subscriber)) {
                    subscriber.Channel.Writer.TryComplete();
                }
            }

            /// <summary>
            /// Coalesces a request for the durable reader loop to catch up.
            /// </summary>
            internal void Signal() => wakeups.Writer.TryWrite(true);

            /// <summary>
            /// Captures watcher counters without mutating delivery state.
            /// </summary>
            internal TransformDashboardEventWatchDiagnostics GetDiagnostics() =>
                new(SubscriberCount, Volatile.Read(ref readCount), Volatile.Read(ref watcherGeneration), Interlocked.Read(ref lastSequence));

            /// <inheritdoc />
            public void Dispose()
            {
                if (Interlocked.Exchange(ref disposed, 1) != 0) return;
                cancellation.Cancel();
                notification?.Dispose();
                lock (watcherGate) {
                    watcher?.Dispose();
                    watcher = null;
                }
                wakeups.Writer.TryComplete();
                foreach (var subscriber in subscribers.Values) {
                    subscriber.Channel.Writer.TryComplete();
                }
                subscribers.Clear();
                cancellation.Dispose();
            }

            /// <summary>
            /// Attempts to replace the filesystem watcher for the database and its journals.
            /// </summary>
            private bool TryCreateWatcher()
            {
                lock (watcherGate) {
                    if (Volatile.Read(ref disposed) != 0) return false;
                    watcher?.Dispose();
                    watcher = null;
                    var directory = Path.GetDirectoryName(databasePath);
                    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) {
                        return false;
                    }
                    TransformDatabaseActivityWatcher replacement = null;
                    try {
                        replacement = new TransformDatabaseActivityWatcher(databasePath, Signal, OnWatcherError);
                        watcher = replacement;
                        Interlocked.Increment(ref watcherGeneration);
                        return true;
                    }
                    catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) {
                        replacement?.Dispose();
                        return false;
                    }
                }
            }

            /// <summary>
            /// Recreates a failed filesystem watcher and retries durable catch-up.
            /// </summary>
            private void OnWatcherError(Exception error)
            {
                if (TryCreateWatcher()) {
                    Signal();
                }
                else {
                    Dispose();
                }
            }

            /// <summary>
            /// Converts same-process commit notifications into coalesced wake signals.
            /// </summary>
            private async Task PumpNotificationsAsync()
            {
                try {
                    await foreach (var item in notification.Reader.ReadAllAsync(cancellation.Token)) {
                        Signal();
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
                }
                catch (ChannelClosedException) {
                }
            }

            /// <summary>
            /// Debounces wake signals and runs durable catch-up until disposal.
            /// </summary>
            private async Task RunAsync()
            {
                try {
                    await foreach (var wakeup in wakeups.Reader.ReadAllAsync(cancellation.Token)) {
                        if (debounce > TimeSpan.Zero) {
                            await Task.Delay(debounce, cancellation.Token);
                        }
                        while (wakeups.Reader.TryRead(out var pendingWakeup)) {
                        }
                        await CatchUpAsync();
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
                }
            }

            /// <summary>
            /// Reads newly durable invalidations and fans them out to all subscribers.
            /// </summary>
            private async Task CatchUpAsync()
            {
                TransformDashboardInvalidationRead readResult;
                try {
                    Interlocked.Increment(ref readCount);
                    readResult = read(Interlocked.Read(ref lastSequence), CatchUpLimit)
                        ?? new TransformDashboardInvalidationRead([], 0, 0, 0, 0);
                }
                catch when (!cancellation.IsCancellationRequested) {
                    if (!TryCreateWatcher()) {
                        Dispose();
                        return;
                    }
                    await Task.Delay(debounce > TimeSpan.Zero ? debounce : TimeSpan.FromMilliseconds(25), cancellation.Token);
                    Signal();
                    return;
                }
                foreach (var invalidation in readResult.Invalidations.OrderBy(item => item.Sequence)) {
                    var observed = Interlocked.Read(ref lastSequence);
                    if (invalidation.Sequence <= observed) continue;
                    Interlocked.Exchange(ref lastSequence, invalidation.Sequence);
                    foreach (var pair in subscribers) {
                        if (!pair.Value.BufferOrWriteLive(invalidation)) {
                            DisconnectOverflowedSubscriber(pair.Key, pair.Value);
                        }
                    }
                }
                if (readResult.ProjectionRevision > Interlocked.Read(ref lastProjectionRevision)) {
                    Interlocked.Exchange(ref lastProjectionRevision, readResult.ProjectionRevision);
                    var projectionRefresh = TransformService.CreateEventInsightsInvalidation(
                        readResult.ProjectionSequence,
                        DateTimeOffset.UtcNow);
                    foreach (var pair in subscribers) {
                        if (!pair.Value.BufferOrWriteLive(projectionRefresh)) {
                            DisconnectOverflowedSubscriber(pair.Key, pair.Value);
                        }
                    }
                }
                if (readResult.ReviewDecisionRevision > 0
                    && readResult.ReviewDecisionToken > Interlocked.Read(ref lastReviewDecisionToken)) {
                    Interlocked.Exchange(ref lastReviewDecisionToken, readResult.ReviewDecisionToken);
                    var reviewRefresh = TransformService.CreateReviewDecisionInvalidation(
                        Math.Max(readResult.ProjectionSequence, Interlocked.Read(ref lastSequence)),
                        DateTimeOffset.UtcNow,
                        readResult.ReviewSourceIterationId,
                        readResult.ReviewDecisionRevision);
                    foreach (var pair in subscribers) {
                        if (!pair.Value.BufferOrWriteLive(reviewRefresh)) {
                            DisconnectOverflowedSubscriber(pair.Key, pair.Value);
                        }
                    }
                }
                if (readResult.Invalidations.Count >= CatchUpLimit) {
                    Signal();
                }
            }

            /// <summary>
            /// Catches one new subscriber up before releasing its buffered live events.
            /// </summary>
            private async Task CatchUpSubscriberAsync(Guid id, Subscriber subscriber, long afterSequence)
            {
                var cursor = Math.Max(0, afterSequence);
                try {
                    while (!cancellation.IsCancellationRequested) {
                        Interlocked.Increment(ref readCount);
                        var readResult = read(cursor, CatchUpLimit)
                            ?? new TransformDashboardInvalidationRead([], 0, 0, 0, 0);
                        foreach (var invalidation in readResult.Invalidations.OrderBy(item => item.Sequence)) {
                            if (!subscriber.TryWriteCatchUp(invalidation)) {
                                DisconnectOverflowedSubscriber(id, subscriber);
                                return;
                            }
                            cursor = Math.Max(cursor, invalidation.Sequence);
                        }
                        if (readResult.ProjectionRevision > 0) {
                            var projectionRefresh = TransformService.CreateEventInsightsInvalidation(
                                readResult.ProjectionSequence,
                                DateTimeOffset.UtcNow);
                            if (!subscriber.TryWriteCatchUp(projectionRefresh)) {
                                DisconnectOverflowedSubscriber(id, subscriber);
                                return;
                            }
                        }
                        if (readResult.Invalidations.Count < CatchUpLimit
                            && readResult.ReviewDecisionRevision > 0) {
                            var reviewRefresh = TransformService.CreateReviewDecisionInvalidation(
                                Math.Max(readResult.ProjectionSequence, cursor),
                                DateTimeOffset.UtcNow,
                                readResult.ReviewSourceIterationId,
                                readResult.ReviewDecisionRevision);
                            if (!subscriber.TryWriteCatchUp(reviewRefresh)) {
                                DisconnectOverflowedSubscriber(id, subscriber);
                                return;
                            }
                        }
                        if (readResult.Invalidations.Count < CatchUpLimit) break;
                    }
                    if (!subscriber.FinishCatchUp()) {
                        DisconnectOverflowedSubscriber(id, subscriber);
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
                }
                catch (Exception ex) {
                    if (subscribers.TryRemove(id, out var failed)) failed.Channel.Writer.TryComplete(ex);
                }
            }

            /// <summary>
            /// Disconnects a subscriber whose bounded channel cannot accept another item.
            /// </summary>
            private void DisconnectOverflowedSubscriber(Guid id, Subscriber subscriber)
            {
                if (subscribers.TryRemove(new KeyValuePair<Guid, Subscriber>(id, subscriber))) {
                    subscriber.Channel.Writer.TryComplete();
                }
            }
        }
    }

    /// <summary>
    /// Observable state for a shared transform event watcher.
    /// </summary>
    /// <param name="SubscriberCount">Number of active clients.</param>
    /// <param name="ReadCount">Number of durable catch-up reads.</param>
    /// <param name="WatcherGeneration">Number of filesystem watchers created.</param>
    /// <param name="LastSequence">Highest durable sequence observed.</param>
    internal sealed record TransformDashboardEventWatchDiagnostics(
        int SubscriberCount,
        int ReadCount,
        int WatcherGeneration,
        long LastSequence);

    /// <summary>
    /// Dashboard event read methods.
    /// </summary>
    internal sealed partial class TransformService
    {
        /// <summary>
        /// Loads one filtered event page.
        /// </summary>
        internal TransformDashboardEventPage GetTransformDashboardEventPage(string idOrName, TransformEventQuery query)
        {
            return ReadTransformContext(idOrName, (context, database) => {
                var window = database.LoadEventWindow(context.Id, context.Name, query);
                return new TransformDashboardEventPage {
                    TransformId = context.Id,
                    TransformName = context.Name,
                    LastEventSequence = database.LoadLastEventSequence(context.Id),
                    Events = [.. window.Events.Select(evt => ProjectContentArtifactPaths(context, evt))],
                    HasOlder = window.HasOlder,
                    HasNewer = window.HasNewer,
                    TotalCount = window.TotalCount,
                    PageIndex = window.PageIndex
                };
            });
        }

        /// <summary>
        /// Resolves one portable transform content artifact reference.
        /// </summary>
        internal TransformDashboardContentArtifact GetTransformDashboardContentArtifact(
            string idOrName,
            string relativePath) =>
            ResolveDashboardContentArtifact(GetTransformReadContext(idOrName), relativePath);

        /// <summary>
        /// Loads complete text for one validated dashboard content artifact.
        /// </summary>
        internal TransformDashboardContentArtifactText GetTransformDashboardContentArtifactText(
            string idOrName,
            string relativePath)
        {
            var artifact = GetTransformDashboardContentArtifact(idOrName, relativePath);
            var content = StringUtils.NormalizeLineEndings(
                FileUtils.ReadFile(artifact.AbsolutePath, utf8Strict: true));
            return new TransformDashboardContentArtifactText(
                artifact.RelativePath,
                content);
        }

        /// <summary>
        /// Resolves one validated path from a persisted view-tool event.
        /// </summary>
        internal string GetTransformDashboardToolPath(
            string idOrName,
            long eventSequence)
        {
            var transform = GetTransform(idOrName, refreshWorkspaceMetadata: false);
            var evt = TransformDatabase.OpenReadOnly(transform.DatabaseFilePath)
                .LoadEventsAfter(transform, Math.Max(0, eventSequence - 1), 1)
                .SingleOrDefault(candidate => candidate.Sequence == eventSequence)
                ?? throw new FileNotFoundException(
                    $"Transform event `{eventSequence}` was not found.");
            JsonObject attributes;
            try {
                attributes = JsonNode.Parse(evt.AttributesJson ?? string.Empty) as JsonObject;
            }
            catch (System.Text.Json.JsonException ex) {
                throw new InvalidDataException(
                    $"Transform event `{eventSequence}` has invalid tool attributes.",
                    ex);
            }
            var toolName = attributes?["toolName"]?.GetValue<string>();
            var requestedPath = attributes?["path"]?.GetValue<string>().TrimToNull();
            if (!string.Equals(toolName, CopilotTools.View, StringComparison.Ordinal)
                || requestedPath is null) {
                throw new InvalidDataException(
                    $"Transform event `{eventSequence}` does not contain a view-tool path.");
            }
            var workspaceRoot = transform.WorkspaceMetadata?.WorkspaceRoot.TrimToNull()
                ?? transform.Targets
                    .Select(target => target.WorkspaceDirectory.TrimToNull())
                    .FirstOrDefault(path => path is not null)
                ?? throw new InvalidDataException("Transform workspace metadata is unavailable.");
            var path = PathUtils.Normalize(Path.IsPathRooted(requestedPath)
                ? requestedPath
                : Path.Combine(workspaceRoot, requestedPath));
            var allowedRoots = transform.Targets
                .Select(target => target.WorkspaceDirectory.TrimToNull())
                .Append(workspaceRoot)
                .Append(transform.ContextDirectory.TrimToNull())
                .Append(Path.Combine(transform.StateDirectory, Transform.ScratchDirectoryName))
                .Where(root => root is not null)
                .Select(PathUtils.Normalize)
                .Distinct(StringComparer.OrdinalIgnoreCase);
            if (!PathUtils.IsUnderAnyDirectory(path, allowedRoots)) {
                throw new UnauthorizedAccessException(
                    "Tool path is outside the transform workspace, context, and scratch directories.");
            }
            if (!File.Exists(path)) {
                throw new FileNotFoundException("Tool path was not found.", path);
            }
            return path;
        }

        /// <summary>
        /// Loads complete text from one validated view-tool path.
        /// </summary>
        internal TransformDashboardToolPathText GetTransformDashboardToolPathText(
            string idOrName,
            long eventSequence)
        {
            var path = GetTransformDashboardToolPath(idOrName, eventSequence);
            return new TransformDashboardToolPathText(
                path,
                StringUtils.NormalizeLineEndings(FileUtils.ReadFile(path, utf8Strict: true)));
        }

        /// <summary>
        /// Adds validated absolute content paths to dashboard-only event projections.
        /// </summary>
        private static TransformEvent ProjectContentArtifactPaths(
            TransformReadContext context,
            TransformEvent evt)
        {
            if (string.IsNullOrWhiteSpace(evt?.AttributesJson)) {
                return evt;
            }
            JsonObject attributes;
            try {
                attributes = JsonNode.Parse(evt.AttributesJson) as JsonObject;
            }
            catch (System.Text.Json.JsonException) {
                return evt;
            }
            if (attributes is null) {
                return evt;
            }
            bool changed = false;
            if (attributes["promptContextArtifacts"] is JsonArray promptContextArtifacts) {
                foreach (var item in promptContextArtifacts.OfType<JsonObject>()) {
                    if (item["path"] is not JsonValue pathValue
                        || !pathValue.TryGetValue(out string relativePath)
                        || string.IsNullOrWhiteSpace(relativePath)) {
                        continue;
                    }
                    try {
                        item["absolutePath"] =
                            ResolveDashboardContentArtifact(context, relativePath).AbsolutePath;
                        changed = true;
                    }
                    catch (Exception ex) when (ex is ArgumentException
                        or FileNotFoundException
                        or UnauthorizedAccessException) {
                    }
                }
            }
            foreach (var property in attributes.ToList()) {
                string absoluteProperty = property.Key switch {
                    "promptPath" => "promptContentAbsolutePath",
                    "systemPromptPath" => "systemPromptContentAbsolutePath",
                    _ when property.Key.EndsWith("ContentPath", StringComparison.Ordinal) =>
                        $"{property.Key[..^"Path".Length]}AbsolutePath",
                    _ => null
                };
                if (absoluteProperty is null
                    || property.Value is not JsonValue value
                    || !value.TryGetValue(out string relativePath)
                    || string.IsNullOrWhiteSpace(relativePath)) {
                    continue;
                }
                try {
                    attributes[absoluteProperty] =
                        ResolveDashboardContentArtifact(context, relativePath).AbsolutePath;
                    changed = true;
                }
                catch (Exception ex) when (ex is ArgumentException
                    or FileNotFoundException
                    or UnauthorizedAccessException) {
                }
            }
            return changed
                ? evt with { AttributesJson = attributes.ToJsonString() }
                : evt;
        }

        /// <summary>
        /// Resolves and validates one hash-addressed artifact beneath the transform content directory.
        /// </summary>
        internal static TransformDashboardContentArtifact ResolveDashboardContentArtifact(
            Transform transform,
            string relativePath)
        {
            ArgumentNullException.ThrowIfNull(transform, nameof(transform));
            return ResolveDashboardContentArtifact(
                transform.StateDirectory,
                transform.ContentArtifactsDirectory,
                relativePath);
        }

        /// <summary>
        /// Resolves one content artifact from a transform context.
        /// </summary>
        private static TransformDashboardContentArtifact ResolveDashboardContentArtifact(
            TransformReadContext context,
            string relativePath)
        {
            ArgumentNullException.ThrowIfNull(context, nameof(context));
            return ResolveDashboardContentArtifact(
                context.StateDirectory,
                context.ContentArtifactsDirectory,
                relativePath);
        }

        /// <summary>
        /// Resolves one content artifact beneath validated transform storage paths.
        /// </summary>
        private static TransformDashboardContentArtifact ResolveDashboardContentArtifact(
            string stateDirectory,
            string contentArtifactsDirectory,
            string relativePath)
        {
            relativePath = PathUtils.NormalizePathToUnixStyle(relativePath).TrimToNull();
            if (relativePath is null || Path.IsPathRooted(relativePath)) {
                throw new ArgumentException("Content artifact path must be relative.", nameof(relativePath));
            }
            var segments = relativePath.Split(
                '/',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string fileName = segments.Length == 2 ? segments[1] : null;
            string hash = fileName is null ? null : Path.GetFileNameWithoutExtension(fileName);
            if (segments.Length != 2
                || !string.Equals(segments[0], Transform.PromptsDirectory, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetExtension(fileName), ".md", StringComparison.OrdinalIgnoreCase)
                || hash?.Length != 64
                || !hash.All(Uri.IsHexDigit)) {
                throw new ArgumentException(
                    "Content artifact path is not a valid prompt-store reference.",
                    nameof(relativePath));
            }
            string absolutePath = PathUtils.Normalize(Path.Combine(
                stateDirectory,
                relativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!PathUtils.IsWithin(absolutePath, contentArtifactsDirectory)) {
                throw new ArgumentException(
                    "Content artifact path escapes the transform content directory.",
                    nameof(relativePath));
            }
            if (!File.Exists(absolutePath)) {
                throw new FileNotFoundException("Content artifact was not found.", absolutePath);
            }
            RejectLinkedArtifact(new DirectoryInfo(contentArtifactsDirectory));
            RejectLinkedArtifact(new FileInfo(absolutePath));
            return new TransformDashboardContentArtifact(relativePath, absolutePath);
        }

        /// <summary>
        /// Rejects linked or reparse-point artifact components before editor launch.
        /// </summary>
        private static void RejectLinkedArtifact(FileSystemInfo fileSystemInfo)
        {
            fileSystemInfo.Refresh();
            if (fileSystemInfo.LinkTarget is not null
                || (fileSystemInfo.Attributes & FileAttributes.ReparsePoint) != 0) {
                throw new ArgumentException(
                    $"Content artifact component `{fileSystemInfo.FullName}` must not be a symbolic link.");
            }
        }

        /// <summary>
        /// Loads event filter facets.
        /// </summary>
        internal TransformDashboardEventFacets GetTransformDashboardEventFacets(string idOrName)
        {
            return ReadTransformContext(idOrName, (context, database) => {
                var facets = database.LoadDashboardEventFacets(context.Id);
                return facets with {
                    TransformId = context.Id,
                    TransformName = context.Name,
                    LastEventSequence = database.LoadLastEventSequence(context.Id)
                };
            });
        }

        /// <summary>
        /// Loads transform-wide event insights without returning timeline rows.
        /// </summary>
        internal TransformDashboardEventInsights GetTransformDashboardEventInsights(string idOrName)
        {
            return ReadTransformContext(idOrName, (context, database) => {
                var insights = database.LoadEventInsights(context.Id);
                return new TransformDashboardEventInsights {
                    TransformId = context.Id,
                    TransformName = context.Name,
                    LastEventSequence = database.LoadLastEventSequence(context.Id),
                    Insights = insights
                };
            });
        }

        /// <summary>
        /// Loads the newest persisted model and reasoning selection for a transform iteration.
        /// </summary>
        internal TransformRunAgentSelection GetLatestTransformRunAgentSelection(string idOrName)
        {
            return ReadTransformContext(
                idOrName,
                static (context, database) => database.LoadLatestRunAgentSelection(context.Id));
        }

        /// <summary>
        /// Loads compact invalidations after a sequence.
        /// </summary>
        internal IReadOnlyList<TransformDashboardInvalidation> ListTransformDashboardInvalidationsAfter(
            string idOrName,
            long afterSequence,
            int limit = 100)
        {
            return ReadTransformContext(idOrName, (context, database) =>
                (IReadOnlyList<TransformDashboardInvalidation>)[.. database
                .LoadDashboardInvalidationSources(context.Id, afterSequence, limit)
                .Select(source => new TransformDashboardInvalidation {
                    Sequence = source.Sequence,
                    Kind = source.Kind,
                    TargetId = source.TargetId,
                    Timestamp = source.Timestamp,
                    Resources = ResolveDashboardInvalidationResources(source)
                })]);
        }

        /// <summary>
        /// Loads event and event-insight invalidation state from one read snapshot.
        /// </summary>
        internal TransformDashboardInvalidationRead ReadTransformDashboardInvalidationsAfter(
            string idOrName,
            long afterSequence,
            int limit = 100)
        {
            return ReadTransformContext(
                idOrName,
                (context, database) =>
                    database.LoadDashboardInvalidationRead(context.Id, afterSequence, limit));
        }

        /// <summary>
        /// Converts one committed event into a compact dashboard invalidation.
        /// </summary>
        internal static TransformDashboardInvalidation CreateTransformDashboardInvalidation(TransformEvent evt) =>
            new() {
                Sequence = evt.Sequence ?? 0,
                Kind = evt.Kind,
                TargetId = evt.TargetId,
                Timestamp = evt.Timestamp,
                Resources = ResolveDashboardInvalidationResources(new TransformDashboardInvalidationSource(
                    evt.Sequence ?? 0,
                    evt.Kind,
                    evt.Category,
                    evt.IterationId,
                    evt.TargetId,
                    evt.Timestamp))
            };

        /// <summary>
        /// Creates a refresh for a separately committed event-insight projection.
        /// </summary>
        internal static TransformDashboardInvalidation CreateEventInsightsInvalidation(
            long sequence,
            DateTimeOffset timestamp) =>
            new() {
                Sequence = Math.Max(0, sequence),
                Kind = "event-insights.updated",
                Timestamp = timestamp,
                Resources = ["event-insights", "health"]
            };

        /// <summary>
        /// Creates a refresh for separately committed review decisions.
        /// </summary>
        internal static TransformDashboardInvalidation CreateReviewDecisionInvalidation(
            long sequence,
            DateTimeOffset timestamp,
            long sourceIterationId,
            long decisionRevision) =>
            new() {
                Sequence = Math.Max(0, sequence),
                Kind = "review.decisions.updated",
                Timestamp = timestamp,
                Resources = ["review"],
                ReviewSourceIterationId = Math.Max(0, sourceIterationId),
                ReviewDecisionRevision = Math.Max(0, decisionRevision)
            };

        /// <summary>
        /// Coalesces invalidations for one committed sequence without losing any affected resource.
        /// </summary>
        internal static TransformDashboardInvalidation MergeInvalidations(
            TransformDashboardInvalidation left,
            TransformDashboardInvalidation right)
        {
            ArgumentNullException.ThrowIfNull(left, nameof(left));
            ArgumentNullException.ThrowIfNull(right, nameof(right));
            if (left.Sequence != right.Sequence) {
                throw new ArgumentException("Only invalidations for the same sequence can be merged.");
            }
            var newest = right.Timestamp >= left.Timestamp ? right : left;
            var targetId = string.IsNullOrWhiteSpace(left.TargetId)
                ? right.TargetId
                : string.IsNullOrWhiteSpace(right.TargetId)
                    || string.Equals(left.TargetId, right.TargetId, StringComparison.OrdinalIgnoreCase)
                        ? left.TargetId
                        : null;
            var reviewOwner = (left.ReviewSourceIterationId ?? 0, left.ReviewDecisionRevision ?? 0)
                .CompareTo((right.ReviewSourceIterationId ?? 0, right.ReviewDecisionRevision ?? 0)) >= 0
                    ? left
                    : right;
            return new TransformDashboardInvalidation {
                Sequence = left.Sequence,
                Kind = newest.Kind ?? left.Kind ?? right.Kind,
                TargetId = targetId,
                Timestamp = left.Timestamp >= right.Timestamp ? left.Timestamp : right.Timestamp,
                ReviewSourceIterationId = reviewOwner.ReviewSourceIterationId,
                ReviewDecisionRevision = reviewOwner.ReviewDecisionRevision,
                Resources = [.. (left.Resources ?? [])
                    .Concat(right.Resources ?? [])
                    .Where(resource => !string.IsNullOrWhiteSpace(resource))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(resource => resource, StringComparer.Ordinal)]
            };
        }

        /// <summary>
        /// Compares invalidation payloads after same-sequence coalescing.
        /// </summary>
        internal static bool InvalidationsEqual(
            TransformDashboardInvalidation left,
            TransformDashboardInvalidation right) =>
            ReferenceEquals(left, right)
                || left is not null
                    && right is not null
                    && left.Sequence == right.Sequence
                    && left.Timestamp == right.Timestamp
                    && string.Equals(left.Kind, right.Kind, StringComparison.Ordinal)
                    && string.Equals(left.TargetId, right.TargetId, StringComparison.OrdinalIgnoreCase)
                    && left.ReviewSourceIterationId == right.ReviewSourceIterationId
                    && left.ReviewDecisionRevision == right.ReviewDecisionRevision
                    && (left.Resources ?? []).SequenceEqual(right.Resources ?? [], StringComparer.Ordinal);

        /// <summary>
        /// Maps an event domain to affected dashboard resources.
        /// </summary>
        internal static IReadOnlyList<string> ResolveDashboardInvalidationResources(
            TransformDashboardInvalidationSource source)
        {
            var resources = new HashSet<string>(StringComparer.Ordinal) {
                "events",
                "event-facets"
            };
            if (source.IterationId is not null) {
                resources.Add("event-insights");
            }
            switch (source.Category) {
            case TransformEventTaxonomy.Contract:
                resources.Add("contract");
                resources.Add("status");
                resources.Add("evidence");
                resources.Add("health");
                break;
            case TransformEventTaxonomy.Classification:
            case TransformEventTaxonomy.Review:
                resources.Add("review");
                resources.Add("evidence");
                resources.Add("status");
                break;
            case TransformEventTaxonomy.Evidence:
                resources.Add("evidence");
                resources.Add("changes");
                resources.Add("review");
                resources.Add("status");
                break;
            case TransformEventTaxonomy.Execution:
            case TransformEventTaxonomy.Agents:
                resources.Add("health");
                resources.Add("status");
                break;
            case TransformEventTaxonomy.Governance:
                resources.Add("health");
                resources.Add("status");
                break;
            default:
                resources.Add("health");
                resources.Add("status");
                break;
            }
            if (!string.IsNullOrWhiteSpace(source.TargetId)) {
                resources.Add("targets");
            }
            if (source.Kind is TransformEventKinds.Iteration.Started
                or TransformEventKinds.Iteration.Completed
                or TransformEventKinds.Iteration.Failed or TransformEventKinds.Iteration.Canceled) {
                resources.Add("catalog");
            }
            if (source.Kind is TransformEventKinds.Iteration.Started
                or TransformEventKinds.Iteration.Completed
                or TransformEventKinds.Iteration.Failed or TransformEventKinds.Iteration.Canceled) {
                resources.Add("review");
            }
            return [.. resources.OrderBy(resource => resource, StringComparer.Ordinal)];
        }
    }
}

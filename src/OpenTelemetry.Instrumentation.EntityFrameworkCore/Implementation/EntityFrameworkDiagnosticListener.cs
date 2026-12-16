// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using OpenTelemetry.Internal;
using OpenTelemetry.Trace;
using ActivitySourceFactory = OpenTelemetry.Trace.ActivitySourceFactory;

namespace OpenTelemetry.Instrumentation.EntityFrameworkCore.Implementation;

internal sealed class EntityFrameworkDiagnosticListener : ListenerHandler
{
    internal const string DiagnosticSourceName = "Microsoft.EntityFrameworkCore";

    internal const string EntityFrameworkCoreCommandExecuting = "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting";
    internal const string EntityFrameworkCoreCommandExecuted = "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted";
    internal const string EntityFrameworkCoreCommandCanceled = "Microsoft.EntityFrameworkCore.Database.Command.CommandCanceled";
    internal const string EntityFrameworkCoreCommandError = "Microsoft.EntityFrameworkCore.Database.Command.CommandError";

    internal static readonly Version SemanticConventionsVersion = new(1, 24, 0);
    internal static readonly ActivitySource ActivitySource = CompletionLifetime.CreateActivitySource(SemanticConventionsVersion);

    private static readonly Version SemanticConventionsVersionNew = new(1, 45, 0);
    private static readonly ActivitySource ActivitySourceNew = CompletionLifetime.CreateActivitySource(SemanticConventionsVersionNew);
    private static readonly ActivitySource ActivitySourceBoth = CompletionLifetime.CreateActivitySource(null);
    private static readonly string ActivityName = ActivitySource.Name + ".Execute";

    private readonly PropertyFetcher<DbCommand> commandFetcher = new("Command");
    private readonly PropertyFetcher<Guid> commandIdFetcher = new("CommandId");
    private readonly PropertyFetcher<object> dbContextFetcher = new("Context");
    private readonly PropertyFetcher<object> dbContextDatabaseFetcher = new("Database");
    private readonly PropertyFetcher<string> providerNameFetcher = new("ProviderName");
    private readonly EntityFrameworkInstrumentationOptions options;
    private readonly CompletionListener completionListener;

    public EntityFrameworkDiagnosticListener(DiagnosticListener source, EntityFrameworkInstrumentationOptions? options)
        : base(source.Name)
    {
        this.options = options ?? new EntityFrameworkInstrumentationOptions();

        // The source owns completion for commands that outlive their TracerProvider.
        this.completionListener = CompletionLifetime.GetCompletionListener(source);
    }

    public override bool SupportsNullActivity => true;

    public override void OnEventWritten(string name, object? payload)
    {
        if (name == EntityFrameworkCoreCommandExecuting)
        {
            this.StartCommandActivity(payload);
        }
    }

    internal static bool IsHandledEvent(string eventName)
        => eventName == EntityFrameworkCoreCommandExecuting || IsCompletionEvent(eventName);

    internal static bool IsCommandActivitySource(ActivitySource source) =>
        ReferenceEquals(source, ActivitySource)
        || ReferenceEquals(source, ActivitySourceNew)
        || ReferenceEquals(source, ActivitySourceBoth);

    private static void DiscardCommandActivity(Activity activity, bool deferUntilChildStops = false)
    {
        if (activity.Id != null && !activity.IsStopped)
        {
            activity.IsAllDataRequested = false;
            activity.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
            if (deferUntilChildStops)
            {
                DeferredCommandActivity.Complete(activity);
            }
            else
            {
                DeferredCommandActivity.Stop(activity);
            }
        }
    }

    private static bool IsCompletionEvent(string eventName) => eventName is
        EntityFrameworkCoreCommandExecuted or
        EntityFrameworkCoreCommandCanceled or
        EntityFrameworkCoreCommandError;

    private void StartCommandActivity(object? payload)
    {
        if (!this.commandFetcher.TryFetch(payload, out var command) || !this.commandIdFetcher.TryFetch(payload, out var commandId))
        {
            EntityFrameworkInstrumentationEventSource.Log.NullPayload(nameof(EntityFrameworkDiagnosticListener), EntityFrameworkCoreCommandExecuting);
            return;
        }

        var activitySource =
            this.options.EmitNewAttributes && this.options.EmitOldAttributes ? ActivitySourceBoth :
            this.options.EmitNewAttributes ? ActivitySourceNew :
            ActivitySource;

        // Start after the connection opened, immediately before the provider executes the command.
        // A failed open can occur after CommandCreated with no matching command completion.
        var activity = activitySource.CreateActivity(ActivityName, ActivityKind.Client);
        if (activity == null)
        {
            return;
        }

        try
        {
            if (CompletionLifetime.IsCollectible)
            {
                CollectibleActivityRestoration.Track(activity);
            }

            activity.Start();

            var connection = command.Connection;
            var database = connection?.Database;
            activity.DisplayName = database ?? activity.OperationName;

            if (activity.IsAllDataRequested && !this.TryEnrichCommandActivity(activity, command, connection, database, payload))
            {
                // Unwind before the provider executes so its spans can use the original parent.
                DiscardCommandActivity(activity);
                return;
            }

            if (!this.completionListener.TryTrackCommandActivity(command, commandId, activity))
            {
                DiscardCommandActivity(activity);
            }
        }
        catch
        {
            // Starting or enriching the span failed before the execution could track it.
            DiscardCommandActivity(activity);
            throw;
        }
    }

    private bool TryEnrichCommandActivity(
        Activity activity,
        DbCommand command,
        DbConnection? connection,
        string? database,
        object? payload)
    {
        string? providerName = null;
        if (this.dbContextFetcher.TryFetch(payload, out var dbContext) && dbContext != null)
        {
            var dbContextDatabase = this.dbContextDatabaseFetcher.Fetch(dbContext);
            providerName = this.providerNameFetcher.Fetch(dbContextDatabase);
        }

        var providerOrCommandName = providerName ?? command.GetType().FullName;
        this.AddDbSystemNameTag(activity, providerOrCommandName);

        // Embedded databases such as SQLite use DataSource for a path, not a server address.
        if (EntityFrameworkProviderInfo.HasServerAddressDataSource(providerOrCommandName)
            && connection?.DataSource is { Length: > 0 } dataSource)
        {
            var connectionDetails = SqlConnectionDetails.ParseFromDataSource(dataSource);
            var serverAddress = connectionDetails.ServerHostName ?? connectionDetails.ServerIpAddress;
            if (!string.IsNullOrEmpty(serverAddress))
            {
                this.AddTag(activity, ("peer.service", SemanticConventions.AttributeServerAddress), serverAddress);
                if (this.options.EmitNewAttributes && connectionDetails.BoxedPort is { } port)
                {
                    activity.AddTag(SemanticConventions.AttributeServerPort, port);
                }
            }
        }

        this.AddTag(activity, (SemanticConventions.AttributeDbName, SemanticConventions.AttributeDbNamespace), database);

        try
        {
            if (this.options.Filter?.Invoke(providerName, command) == false)
            {
                EntityFrameworkInstrumentationEventSource.Log.CommandIsFilteredOut(activity.OperationName);
                return false;
            }
        }
        catch (Exception ex)
        {
            EntityFrameworkInstrumentationEventSource.Log.CommandFilterException(ex);
            return false;
        }

        if (this.options.EmitNewAttributes && this.options.SetDbQueryParameters)
        {
            SqlParameterProcessor.AddQueryParameters(activity, command);
        }

        switch (command.CommandType)
        {
            case CommandType.StoredProcedure:
                DatabaseSemanticConventionHelper.ApplyConventionsForStoredProcedure(
                    activity,
                    command.CommandText,
                    this.options.EmitOldAttributes,
                    this.options.EmitNewAttributes);
                break;
            case CommandType.Text:
                EntityFrameworkQueryTextProcessor.Apply(activity, command.CommandText, providerOrCommandName, this.options.EmitOldAttributes, this.options.EmitNewAttributes);
                break;
            default:
                break;
        }

        try
        {
            this.options.EnrichWithIDbCommand?.Invoke(activity, command);
        }
        catch (Exception ex)
        {
            EntityFrameworkInstrumentationEventSource.Log.EnrichmentException(nameof(EntityFrameworkCoreCommandExecuting), ex);
        }

        return true;
    }

    private void AddTag(Activity activity, (string Old, string New) attributes, string? value)
        => this.AddTag(activity, attributes, (value, value));

    private void AddTag(Activity activity, (string Old, string New) attributes, (string? Old, string? New) values)
    {
        if (this.options.EmitOldAttributes)
        {
            activity.AddTag(attributes.Old, values.Old);
        }

        if (this.options.EmitNewAttributes)
        {
            activity.AddTag(attributes.New, values.New);
        }
    }

    private void AddDbSystemNameTag(Activity activity, string? providerOrCommandName)
    {
        var values = EntityFrameworkProviderInfo.GetDbSystemNames(providerOrCommandName);

        // Custom tag for backwards compatibility only
        if (this.options.EmitOldAttributes &&
            values == (DbSystems.OtherSql, DbSystemNames.OtherSql))
        {
            activity.AddTag("ef.provider", providerOrCommandName);
        }

        this.AddTag(activity, (SemanticConventions.AttributeDbSystem, SemanticConventions.AttributeDbSystemName), values);
    }

    internal static class CompletionLifetime
    {
        private static readonly ConditionalWeakTable<DiagnosticListener, Lazy<CompletionListener>> CompletionListeners = new();

        static CompletionLifetime()
        {
            if (EntityFrameworkLoadContext.IsCollectible)
            {
                EntityFrameworkLoadContext.RegisterCleanup(ReleaseSubscriptions);
            }
        }

        internal static bool IsCollectible => EntityFrameworkLoadContext.IsCollectible;

        internal static bool IsUnloading => EntityFrameworkLoadContext.IsUnloading;

        // Initialize this holder before ActivitySource calls external listeners. The unload
        // callback can then run independently of the EF listener's static initialization.
        internal static ActivitySource CreateActivitySource(Version? version) =>
            ActivitySourceFactory.Create<EntityFrameworkDiagnosticListener>(version);

        internal static CompletionListener GetCompletionListener(DiagnosticListener source)
        {
            var listener = CompletionListeners.GetValue(source, static diagnosticListener => new(() => new(diagnosticListener))).Value;
            if (IsUnloading)
            {
                // Unloading can start while Lazy is still publishing the subscription.
                _ = CompletionListeners.Remove(source);
                listener.ReleaseOnUnload();
            }

            return listener;
        }

        private static void ReleaseSubscriptions()
        {
            try
            {
                // Discarding an unfinished command can resume a detached child from an ActivityStopped callback.
                CollectibleActivityRestoration.EnableForUnload();

                // A shared EF diagnostic source can outlive every tracer provider and this assembly.
                // The .NET runtime implements table enumeration for both assets.
                var registrations = (IEnumerable<KeyValuePair<DiagnosticListener, Lazy<CompletionListener>>>)(object)CompletionListeners;
                foreach (var registration in registrations)
                {
                    _ = CompletionListeners.Remove(registration.Key);
                    if (registration.Value.IsValueCreated)
                    {
                        registration.Value.Value.ReleaseOnUnload();
                    }
                }
            }
            finally
            {
                DeferredCommandActivity.StopObservingWhenIdle();
            }
        }
    }

    internal sealed class CompletionListener : ListenerHandler
    {
        private const int MinimumPruneThreshold = 64;

        private readonly object gate = new();
        private readonly DiagnosticListener source;
        private readonly LinkedList<WeakReference<CommandActivities>> pendingCommands = new();

        // A shared completion listener can outlive the collectible types of its payloads.
        private readonly ConditionalWeakTable<Type, CompletionPayloadFetchers> payloadFetchers = new();

#if NET
        private readonly ConditionalWeakTable<DbCommand, CommandActivities> activeCommands = [];
#else
        private readonly ConditionalWeakTable<DbCommand, CommandActivities> activeCommands = new();
#endif

        private IDisposable? subscription;
        private volatile bool hasPendingCommands;
        private int pruneThreshold = MinimumPruneThreshold;

        public CompletionListener(DiagnosticListener source)
            : base(source.Name)
        {
            this.source = source;
            if (!CompletionLifetime.IsCollectible)
            {
                _ = this.Subscribe();
            }
        }

        public override bool SupportsNullActivity => true;

        public override void OnEventWritten(string name, object? payload)
        {
            // DiagnosticListener dispatches all written events to subscribed observers.
            if (!this.hasPendingCommands
                || !IsCompletionEvent(name)
                || payload == null)
            {
                return;
            }

            var fetchers = this.GetPayloadFetchers(payload);
            if (!fetchers.Command.TryFetch(payload, out var command) || !fetchers.CommandId.TryFetch(payload, out var commandId))
            {
                return;
            }

            // DiagnosticSource calls subscribers in the same order at start and completion. Unwind
            // all spans for this command in reverse order so a later span never reattaches a stopped one.
            for (var pending = this.TakeCommandActivities(command, commandId); pending != null; pending = pending.Previous)
            {
                if (pending.Activity is not { } activity)
                {
                    continue;
                }

                try
                {
                    this.CompleteActivity(activity, name, payload);
                }
                catch (Exception ex)
                {
                    EntityFrameworkInstrumentationEventSource.Log.UnknownErrorProcessingEvent(this.SourceName, name, ex);
                }
            }
        }

        public bool TryTrackCommandActivity(DbCommand command, Guid commandId, Activity activity)
        {
            bool subscribeWhilePending;
            lock (this.gate)
            {
                if (CompletionLifetime.IsUnloading)
                {
                    return false;
                }

                var activities = this.activeCommands.GetValue(command, static _ => new());
                activities.Add(commandId, activity);
                if (activities.PendingNode.List == null)
                {
                    this.pendingCommands.AddLast(activities.PendingNode);
                }

                // Commands without completion events can be collected. The weak index is used
                // only to determine whether the source needs to publish terminal events.
                if (this.pendingCommands.Count >= this.pruneThreshold)
                {
                    this.PruneCollectedCommands();
                    this.pruneThreshold = Math.Max(MinimumPruneThreshold, this.pendingCommands.Count * 2);
                }

                this.hasPendingCommands = true;
                subscribeWhilePending = CompletionLifetime.IsCollectible && this.subscription == null;
            }

            if (subscribeWhilePending)
            {
                try
                {
                    this.SubscribeWhilePending();
                }
                finally
                {
                    // Unload can stop the tracked activity while the subscription is being published.
                    if (activity.IsStopped && ReferenceEquals(Activity.Current, activity))
                    {
                        DeferredCommandActivity.Stop(activity);
                    }
                }
            }

            return true;
        }

        public void ReleaseOnUnload()
        {
            var current = Activity.Current;
            var threadId = Environment.CurrentManagedThreadId;
            List<PendingActivity>? unfinished = null;
            IDisposable? subscriptionToDispose;
            lock (this.gate)
            {
                // Claim unfinished executions in reverse order so nested spans unwind first.
                for (var entry = this.pendingCommands.Last; entry != null;)
                {
                    var previous = entry.Previous;
                    if (!entry.Value.TryGetTarget(out var command))
                    {
                        this.pendingCommands.Remove(entry);
                    }
                    else if (this.subscription != null && !command.ContainsInCurrentFlow(current, threadId))
                    {
                        // Another thread may have inherited the activity without owning its ambient state.
                        if (!command.IsRetainedAfterUnload)
                        {
                            command.RetainAfterUnload(new AbandonedCommandCleanup(this, entry));
                        }
                    }
                    else
                    {
                        if (command.TakeAll() is { } activities)
                        {
                            (unfinished ??= []).Add(activities);
                        }

                        this.pendingCommands.Remove(entry);
                    }

                    entry = previous;
                }

                subscriptionToDispose = this.DetachSubscriptionWhenIdle();
            }

            try
            {
                if (unfinished == null)
                {
                    return;
                }

                foreach (var activities in unfinished)
                {
                    for (var pending = activities; pending != null; pending = pending.Previous)
                    {
                        if (pending.Activity is not { } activity)
                        {
                            continue;
                        }

                        try
                        {
                            DiscardCommandActivity(activity, deferUntilChildStops: true);
                        }
                        catch (Exception ex)
                        {
                            EntityFrameworkInstrumentationEventSource.Log.UnknownErrorProcessingEvent(this.SourceName, nameof(this.ReleaseOnUnload), ex);
                        }
                    }
                }
            }
            finally
            {
                subscriptionToDispose?.Dispose();
            }
        }

        private IDisposable Subscribe()
        {
            var observer = new DiagnosticSourceListener(this, EntityFrameworkInstrumentationEventSource.Log.UnknownErrorProcessingEvent);
            return this.source.Subscribe(observer, (name, _, _) => IsCompletionEvent(name) && this.HasPendingCommands());
        }

        private void SubscribeWhilePending()
        {
            // Subscribing can call external code. It may unload the context or complete a
            // command before Subscribe returns, so adopt the token only if still needed.
            var candidate = this.Subscribe();
            lock (this.gate)
            {
                if (!CompletionLifetime.IsUnloading && this.hasPendingCommands && this.subscription == null)
                {
                    this.subscription = candidate;
                    return;
                }
            }

            candidate.Dispose();
        }

        private void UpdatePendingCommands()
        {
            // A retained token also owns older observers. Release the collectible
            // subscription when the last command completes, including after disposal.
            this.DetachSubscriptionWhenIdle()?.Dispose();
        }

        private IDisposable? DetachSubscriptionWhenIdle()
        {
            this.hasPendingCommands = this.pendingCommands.Count != 0;
            if (this.hasPendingCommands)
            {
                return null;
            }

            var idleSubscription = this.subscription;
            this.subscription = null;
            return idleSubscription;
        }

        private bool MightStillOwnCommand(LinkedListNode<WeakReference<CommandActivities>> entry)
        {
            if (!Monitor.TryEnter(this.gate))
            {
                return true;
            }

            try
            {
                return entry.List == this.pendingCommands;
            }
            finally
            {
                Monitor.Exit(this.gate);
            }
        }

        private void ReleaseAbandonedCommand(LinkedListNode<WeakReference<CommandActivities>> entry)
        {
            IDisposable? subscriptionToDispose;
            lock (this.gate)
            {
                if (entry.List != this.pendingCommands)
                {
                    return;
                }

                if (entry.Value.TryGetTarget(out var command))
                {
                    _ = command.TakeAll();
                }

                this.pendingCommands.Remove(entry);
                subscriptionToDispose = this.DetachSubscriptionWhenIdle();
            }

            try
            {
                subscriptionToDispose?.Dispose();
            }
            catch (Exception ex)
            {
                EntityFrameworkInstrumentationEventSource.Log.UnknownErrorProcessingEvent(this.SourceName, nameof(this.ReleaseAbandonedCommand), ex);
            }
        }

        private bool HasPendingCommands()
        {
            if (!this.hasPendingCommands)
            {
                return false;
            }

            lock (this.gate)
            {
                // After the last provider is disposed, this predicate runs for every terminal
                // event. Probe the front and only visit nodes that must be removed.
                while (this.pendingCommands.First is { } first && !first.Value.TryGetTarget(out _))
                {
                    this.pendingCommands.RemoveFirst();
                }

                this.UpdatePendingCommands();
                return this.hasPendingCommands;
            }
        }

        private void PruneCollectedCommands()
        {
            var pending = this.pendingCommands.First;
            while (pending != null)
            {
                var next = pending.Next;
                if (!pending.Value.TryGetTarget(out _))
                {
                    this.pendingCommands.Remove(pending);
                }

                pending = next;
            }
        }

        private PendingActivity? TakeCommandActivities(DbCommand command, Guid commandId)
        {
            lock (this.gate)
            {
                if (!this.activeCommands.TryGetValue(command, out var activities))
                {
                    return null;
                }

                var pending = activities.Take(commandId);
                if (pending != null)
                {
                    this.pendingCommands.Remove(activities.PendingNode);
                    this.UpdatePendingCommands();
                }

                return pending;
            }
        }

        private CompletionPayloadFetchers GetPayloadFetchers(object payload) =>
            this.payloadFetchers.GetValue(payload.GetType(), static _ => new());

        private void CompleteActivity(Activity activity, string name, object payload)
        {
            try
            {
                if (name == EntityFrameworkCoreCommandError && activity.IsAllDataRequested)
                {
                    if (this.GetPayloadFetchers(payload).Exception.TryFetch(payload, out var exception))
                    {
                        activity.SetStatus(ActivityStatusCode.Error);
                        activity.SetTag(SemanticConventions.AttributeErrorType, exception.GetType().FullName);
                    }
                    else
                    {
                        EntityFrameworkInstrumentationEventSource.Log.NullPayload(nameof(EntityFrameworkDiagnosticListener), name);
                    }
                }
            }
            finally
            {
                DeferredCommandActivity.Complete(activity);
            }
        }

        private sealed class CompletionPayloadFetchers
        {
            public PropertyFetcher<DbCommand> Command { get; } = new(nameof(Command));

            public PropertyFetcher<Guid> CommandId { get; } = new(nameof(CommandId));

            public PropertyFetcher<Exception> Exception { get; } = new(nameof(Exception));
        }

        private sealed class AbandonedCommandCleanup(CompletionListener listener, LinkedListNode<WeakReference<CommandActivities>> entry)
        {
            ~AbandonedCommandCleanup()
            {
                // A custom subscription can run application code when disposed.
                if (listener.MightStillOwnCommand(entry))
                {
                    _ = ThreadPool.UnsafeQueueUserWorkItem(static state => ((AbandonedCommandCleanup)state!).Release(), this);
                }
            }

            private void Release() => listener.ReleaseAbandonedCommand(entry);
        }
    }

    private sealed class CommandActivities
    {
        private Guid id;
        private PendingActivity? latest;
        private ConditionalWeakTable<Activity, object>? retainedActivities;
        private int trackingThreadId;

        public CommandActivities()
        {
            this.PendingNode = new(new WeakReference<CommandActivities>(this));
        }

        public LinkedListNode<WeakReference<CommandActivities>> PendingNode { get; }

        public bool IsRetainedAfterUnload => this.retainedActivities != null;

        public void Add(Guid commandId, Activity activity)
        {
            // A provider can reuse its command after a failed execution with no completion event.
            if (this.id != commandId)
            {
                this.id = commandId;
                this.latest = null;
            }

            if (this.latest == null && CompletionLifetime.IsCollectible)
            {
                this.trackingThreadId = Environment.CurrentManagedThreadId;
            }

            this.latest = new PendingActivity(activity, this.latest);
        }

        public PendingActivity? Take(Guid commandId) => this.id == commandId ? this.TakeAll() : null;

        public bool ContainsInCurrentFlow(Activity? current, int threadId)
        {
            if (this.trackingThreadId != threadId)
            {
                return false;
            }

            for (var activity = current; activity != null; activity = DeferredCommandActivity.GetAmbientParent(activity))
            {
                for (var pending = this.latest; pending != null; pending = pending.Previous)
                {
                    if (ReferenceEquals(pending.Activity, activity))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public void RetainAfterUnload(object cleanup)
        {
            // Both the command owner and at least one of its activities must stay reachable.
            this.retainedActivities = new();
            for (var pending = this.latest; pending != null; pending = pending.Previous)
            {
                if (pending.Activity is { } activity)
                {
                    this.retainedActivities.Add(activity, cleanup);
                    pending.Weaken(activity);
                }
            }
        }

        public PendingActivity? TakeAll()
        {
            var pending = this.latest;
            this.latest = null;
            this.retainedActivities = null;
            return pending;
        }
    }

    private sealed class PendingActivity(Activity activity, PendingActivity? previous)
    {
        private object activityReference = activity;

        public Activity? Activity
        {
            get
            {
                if (this.activityReference is Activity strongActivity)
                {
                    return strongActivity;
                }

                _ = ((WeakReference<Activity>)this.activityReference).TryGetTarget(out var target);
                return target;
            }
        }

        public PendingActivity? Previous { get; } = previous;

        public void Weaken(Activity target) => this.activityReference = new WeakReference<Activity>(target);
    }
}

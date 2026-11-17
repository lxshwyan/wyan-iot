using System.Collections.Concurrent;
using System.Threading.Channels;
using IoTPlatform.BuildingBlocks.Drivers;

namespace IoTPlatform.Modules.DriverRuntime;

public enum DriverRuntimeState
{
    Starting,
    Running,
    Stopping,
    Stopped,
    Faulted
}

public sealed record DriverRuntimeSnapshot(
    Guid InstanceId,
    string DriverId,
    string DriverVersion,
    Guid DeviceId,
    DriverRuntimeState State,
    long Operations,
    long Failures,
    long Timeouts,
    long DroppedPushMessages,
    int ActiveOperations,
    DateTimeOffset StartedAt,
    string? LastError);

public sealed class DriverRuntimeManager : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, IPlatformDriverFactory> _factories = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, RuntimeInstance> _instances = new();
    private readonly ConcurrentDictionary<Guid, DriverRuntimeSnapshot> _failedStarts = new();

    public void Register(IPlatformDriverFactory factory)
    {
        factory.Manifest.Validate();
        if (!DriverContractVersion.IsCompatible(factory.Manifest.PlatformContractRange))
            throw new DriverContractException("driver.runtime.incompatible_contract", $"Driver requires platform contract {factory.Manifest.PlatformContractRange}; host provides {DriverContractVersion.Current}.");
        var key = Key(factory.Manifest.DriverId, factory.Manifest.Version);
        if (!_factories.TryAdd(key, factory))
            throw new DriverContractException("driver.runtime.duplicate_factory", $"Driver {key} is already registered.");
    }

    public IReadOnlyList<DriverManifest> ListManifests() => _factories.Values
        .Select(factory => factory.Manifest)
        .OrderBy(manifest => manifest.DriverId, StringComparer.Ordinal)
        .ThenBy(manifest => manifest.Version, StringComparer.Ordinal)
        .ToArray();

    public DriverManifest ResolveManifest(string driverId, string versionRange)
    {
        var manifests = _factories.Values.Select(factory => factory.Manifest)
            .Where(manifest => manifest.DriverId.Equals(driverId, StringComparison.OrdinalIgnoreCase)
                && DriverVersionRange.Matches(manifest.Version, versionRange))
            .OrderByDescending(manifest => Version.Parse(manifest.Version.Split('-', '+')[0]))
            .ToArray();
        return manifests.FirstOrDefault()
            ?? throw new DriverContractException("driver.runtime.factory_not_found", $"No registered {driverId} driver matches {versionRange}.");
    }

    public async ValueTask<DriverRuntimeSnapshot> StartAsync(
        string driverId,
        string version,
        DriverStartContext context,
        CancellationToken cancellationToken = default)
    {
        if (!_factories.TryGetValue(Key(driverId, version), out var factory))
            throw new DriverContractException("driver.runtime.factory_not_found", $"Driver {driverId}@{version} is not registered.");
        if (factory.Manifest.IsolationMode is not DriverIsolationMode.InProcess)
            throw new DriverContractException("driver.runtime.isolation_unavailable", $"Isolation mode {factory.Manifest.IsolationMode} requires a dedicated runtime host.");
        if (_instances.ContainsKey(context.InstanceId))
            throw new DriverContractException("driver.runtime.instance_exists", $"Instance {context.InstanceId} already exists.");
        _failedStarts.TryRemove(context.InstanceId, out _);

        var sameDriverCount = _instances.Values.Count(instance => instance.Driver.Manifest.DriverId.Equals(driverId, StringComparison.OrdinalIgnoreCase));
        if (sameDriverCount >= factory.Manifest.ResourceLimits.MaxInstances)
            throw new DriverContractException("driver.runtime.instance_limit", "Driver instance limit has been reached.");

        var instance = new RuntimeInstance(factory.Create(), context);
        if (!_instances.TryAdd(context.InstanceId, instance))
        {
            await instance.DisposeAsync();
            throw new DriverContractException("driver.runtime.instance_exists", $"Instance {context.InstanceId} already exists.");
        }

        try
        {
            await instance.StartAsync(cancellationToken);
            return instance.Snapshot();
        }
        catch (Exception exception)
        {
            instance.MarkFaulted(exception.Message);
            _failedStarts[context.InstanceId] = instance.Snapshot();
            _instances.TryRemove(context.InstanceId, out _);
            await instance.DisposeAsync();
            throw;
        }
    }

    public async ValueTask StopAsync(Guid instanceId, CancellationToken cancellationToken = default)
    {
        _failedStarts.TryRemove(instanceId, out _);
        if (!_instances.TryRemove(instanceId, out var instance))
            return;

        await instance.StopAsync(cancellationToken);
        await instance.DisposeAsync();
    }

    public async ValueTask<DriverRuntimeSnapshot> ReloadAsync(Guid instanceId, CancellationToken cancellationToken = default)
    {
        if (!_instances.TryGetValue(instanceId, out var current))
            throw new DriverContractException("driver.runtime.instance_not_found", $"Instance {instanceId} was not found.");

        var context = current.Context;
        var manifest = current.Driver.Manifest;
        await StopAsync(instanceId, cancellationToken);
        return await StartAsync(manifest.DriverId, manifest.Version, context, cancellationToken);
    }

    public ValueTask<DriverReadResult> ReadAsync(Guid instanceId, DriverReadRequest request, CancellationToken cancellationToken = default)
        => Get(instanceId).ExecuteAsync((driver, token) => driver.ReadAsync(request, token), cancellationToken);

    public ValueTask<DriverOperationResult> WriteAsync(Guid instanceId, DriverWriteRequest request, CancellationToken cancellationToken = default)
        => Get(instanceId).ExecuteAsync((driver, token) => driver.WriteAsync(request, token), cancellationToken);

    public ValueTask<DriverOperationResult> InvokeAsync(Guid instanceId, DriverCommandRequest request, CancellationToken cancellationToken = default)
        => Get(instanceId).ExecuteAsync((driver, token) => driver.InvokeAsync(request, token), cancellationToken);

    public ValueTask<IReadOnlyList<DiscoveredDevice>> DiscoverAsync(Guid instanceId, CancellationToken cancellationToken = default)
        => Get(instanceId).ExecuteAsync(async (driver, token) =>
        {
            var devices = new List<DiscoveredDevice>();
            await foreach (var device in driver.DiscoverAsync(token))
                devices.Add(device);
            return (IReadOnlyList<DiscoveredDevice>)devices;
        }, cancellationToken);

    public IAsyncEnumerable<DriverPushMessage> ReadPushMessagesAsync(Guid instanceId, CancellationToken cancellationToken = default)
        => Get(instanceId).ReadPushMessagesAsync(cancellationToken);

    public IAsyncEnumerable<DriverConnectionChange> ReadConnectionChangesAsync(Guid instanceId, CancellationToken cancellationToken = default)
        => Get(instanceId).ReadConnectionChangesAsync(cancellationToken);

    public IAsyncEnumerable<DiscoveredDevice> ReadDiscoveredDevicesAsync(Guid instanceId, CancellationToken cancellationToken = default)
        => Get(instanceId).ReadDiscoveredDevicesAsync(cancellationToken);

    public bool SetDiagnostics(Guid instanceId, bool enabled)
    {
        var driver = Get(instanceId).Driver;
        if (driver is not IPlatformDriverDiagnostics diagnostics)
            return false;
        diagnostics.SetDiagnostics(enabled);
        return true;
    }

    public DriverRuntimeSnapshot GetSnapshot(Guid instanceId) => _instances.TryGetValue(instanceId, out var instance)
        ? instance.Snapshot()
        : _failedStarts.TryGetValue(instanceId, out var failed)
            ? failed
            : throw new DriverContractException("driver.runtime.instance_not_found", $"Driver instance {instanceId} was not found.");

    public IReadOnlyList<DriverRuntimeSnapshot> ListSnapshots() => _instances.Values
        .Select(instance => instance.Snapshot())
        .Concat(_failedStarts.Values)
        .OrderBy(snapshot => snapshot.DeviceId)
        .ToArray();

    public async ValueTask DisposeAsync()
    {
        foreach (var instanceId in _instances.Keys)
            await StopAsync(instanceId);
        _failedStarts.Clear();
    }

    private RuntimeInstance Get(Guid instanceId) => _instances.TryGetValue(instanceId, out var instance)
        ? instance
        : throw new DriverContractException("driver.runtime.instance_not_found", $"Instance {instanceId} was not found.");

    private static string Key(string driverId, string version) => $"{driverId}@{version}";

    private sealed class RuntimeInstance : IDriverDataSink, IAsyncDisposable
    {
        private readonly SemaphoreSlim _operationSlots;
        private readonly Channel<DriverPushMessage> _pushMessages;
        private readonly Channel<DriverConnectionChange> _connectionChanges;
        private readonly Channel<DiscoveredDevice> _discoveredDevices;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly object _stateLock = new();
        private DriverRuntimeState _state = DriverRuntimeState.Starting;
        private long _operations;
        private long _failures;
        private long _timeouts;
        private long _droppedPushMessages;
        private int _activeOperations;
        private string? _lastError;

        public RuntimeInstance(IPlatformDeviceDriver driver, DriverStartContext context)
        {
            Driver = driver;
            Context = context;
            StartedAt = DateTimeOffset.UtcNow;
            _operationSlots = new SemaphoreSlim(driver.Manifest.ResourceLimits.MaxConcurrentOperations);
            _pushMessages = Channel.CreateBounded<DriverPushMessage>(new BoundedChannelOptions(driver.Manifest.ResourceLimits.PushBufferCapacity)
            {
                SingleReader = false,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            });
            _connectionChanges = Channel.CreateBounded<DriverConnectionChange>(new BoundedChannelOptions(64)
            {
                SingleReader = false,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest
            });
            _discoveredDevices = Channel.CreateBounded<DiscoveredDevice>(new BoundedChannelOptions(512)
            {
                SingleReader = false,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest
            });
        }

        public IPlatformDeviceDriver Driver { get; }
        public DriverStartContext Context { get; }
        public DateTimeOffset StartedAt { get; }

        public async ValueTask StartAsync(CancellationToken cancellationToken)
        {
            await ExecuteWithTimeoutAsync(token => Driver.StartAsync(Context, this, token), cancellationToken, countOperation: false);
            SetState(DriverRuntimeState.Running, null);
        }

        public async ValueTask StopAsync(CancellationToken cancellationToken)
        {
            SetState(DriverRuntimeState.Stopping, null);
            _lifetime.Cancel();
            using var timeout = new CancellationTokenSource(Driver.Manifest.ResourceLimits.OperationTimeoutMilliseconds);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            try
            {
                await Driver.StopAsync(linked.Token);
                SetState(DriverRuntimeState.Stopped, null);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                Interlocked.Increment(ref _timeouts);
                SetState(DriverRuntimeState.Faulted, "Stop operation timed out.");
                throw new TimeoutException($"Driver stop exceeded {Driver.Manifest.ResourceLimits.OperationTimeoutMilliseconds} ms.");
            }
            catch (Exception exception)
            {
                SetState(DriverRuntimeState.Faulted, exception.Message);
                throw;
            }
            finally
            {
                _pushMessages.Writer.TryComplete();
            }
        }

        public async ValueTask<T> ExecuteAsync<T>(Func<IPlatformDeviceDriver, CancellationToken, ValueTask<T>> operation, CancellationToken cancellationToken)
        {
            if (_state is not DriverRuntimeState.Running)
                throw new DriverContractException("driver.runtime.not_running", $"Driver instance is {_state}.");

            return await ExecuteWithTimeoutAsync(token => operation(Driver, token), cancellationToken, countOperation: true);
        }

        public IAsyncEnumerable<DriverPushMessage> ReadPushMessagesAsync(CancellationToken cancellationToken)
            => _pushMessages.Reader.ReadAllAsync(cancellationToken);

        public IAsyncEnumerable<DriverConnectionChange> ReadConnectionChangesAsync(CancellationToken cancellationToken)
            => _connectionChanges.Reader.ReadAllAsync(cancellationToken);

        public IAsyncEnumerable<DiscoveredDevice> ReadDiscoveredDevicesAsync(CancellationToken cancellationToken)
            => _discoveredDevices.Reader.ReadAllAsync(cancellationToken);

        public async ValueTask OnDataAsync(DriverPushMessage message, CancellationToken cancellationToken)
        {
            try
            {
                await _pushMessages.Writer.WriteAsync(message, cancellationToken);
            }
            catch (ChannelClosedException)
            {
                Interlocked.Increment(ref _droppedPushMessages);
            }
        }

        public ValueTask OnConnectionChangedAsync(DriverConnectionChange change, CancellationToken cancellationToken)
        {
            if (change.DeviceId != Context.DeviceId)
                throw new DriverContractException("driver.runtime.connection_device_mismatch", "Driver connection event does not belong to the running device instance.");
            return _connectionChanges.Writer.WriteAsync(change, cancellationToken);
        }

        public ValueTask OnDiscoveredAsync(DiscoveredDevice device, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(device.ExternalId))
                throw new DriverContractException("driver.runtime.discovery_identifier_required", "Discovered device externalId is required.");
            return _discoveredDevices.Writer.WriteAsync(device, cancellationToken);
        }

        public DriverRuntimeSnapshot Snapshot() => new(
            Context.InstanceId,
            Driver.Manifest.DriverId,
            Driver.Manifest.Version,
            Context.DeviceId,
            _state,
            Interlocked.Read(ref _operations),
            Interlocked.Read(ref _failures),
            Interlocked.Read(ref _timeouts),
            Interlocked.Read(ref _droppedPushMessages),
            Volatile.Read(ref _activeOperations),
            StartedAt,
            _lastError);

        public void MarkFaulted(string error) => SetState(DriverRuntimeState.Faulted, error);

        public async ValueTask DisposeAsync()
        {
            _lifetime.Cancel();
            _pushMessages.Writer.TryComplete();
            _connectionChanges.Writer.TryComplete();
            _discoveredDevices.Writer.TryComplete();
            await Driver.DisposeAsync();
            _operationSlots.Dispose();
            _lifetime.Dispose();
        }

        private async ValueTask ExecuteWithTimeoutAsync(Func<CancellationToken, ValueTask> operation, CancellationToken cancellationToken, bool countOperation)
        {
            await ExecuteWithTimeoutAsync(async token =>
            {
                await operation(token);
                return true;
            }, cancellationToken, countOperation);
        }

        private async ValueTask<T> ExecuteWithTimeoutAsync<T>(Func<CancellationToken, ValueTask<T>> operation, CancellationToken cancellationToken, bool countOperation)
        {
            await _operationSlots.WaitAsync(cancellationToken);
            if (countOperation)
            {
                Interlocked.Increment(ref _operations);
                Interlocked.Increment(ref _activeOperations);
            }

            using var timeout = new CancellationTokenSource(Driver.Manifest.ResourceLimits.OperationTimeoutMilliseconds);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token, timeout.Token);
            try
            {
                return await operation(linked.Token);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                Interlocked.Increment(ref _timeouts);
                _lastError = "Operation timed out.";
                throw new TimeoutException($"Driver operation exceeded {Driver.Manifest.ResourceLimits.OperationTimeoutMilliseconds} ms.");
            }
            catch (Exception exception)
            {
                Interlocked.Increment(ref _failures);
                _lastError = exception.Message;
                throw;
            }
            finally
            {
                if (countOperation)
                    Interlocked.Decrement(ref _activeOperations);
                _operationSlots.Release();
            }
        }

        private void SetState(DriverRuntimeState state, string? error)
        {
            lock (_stateLock)
            {
                _state = state;
                _lastError = error;
            }
        }
    }
}

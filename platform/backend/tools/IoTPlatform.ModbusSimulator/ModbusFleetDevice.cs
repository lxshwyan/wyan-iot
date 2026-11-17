using System.Buffers.Binary;

namespace IoTPlatform.Tools.ModbusSimulator;

public sealed class ModbusFleetDevice
{
    public const ushort TemperatureAddress = 0;
    public const ushort HumidityAddress = 1;
    public const ushort VoltageAddress = 2;
    public const ushort CurrentAddress = 3;
    public const ushort ActivePowerAddress = 4;
    public const ushort EnergyAddress = 5;
    public const ushort AlarmCodeAddress = 7;
    public const ushort HeartbeatAddress = 8;
    public const ushort SetpointAddress = 10;
    public const ushort UnitIdAddress = 20;
    public const ushort RunningCoilAddress = 0;
    public const ushort AlarmDiscreteAddress = 0;

    private readonly object _sync = new();
    private readonly ushort[] _holdingRegisters = new ushort[64];
    private readonly ushort[] _inputRegisters = new ushort[64];
    private readonly bool[] _coils = new bool[32];
    private readonly bool[] _discreteInputs = new bool[32];
    private double _energyDeciKwh;

    public ModbusFleetDevice(byte unitId)
    {
        if (unitId is 0 or > 247)
            throw new ArgumentOutOfRangeException(nameof(unitId), "Modbus Unit ID must be between 1 and 247.");

        UnitId = unitId;
        _holdingRegisters[SetpointAddress] = checked((ushort)(20 + unitId % 9));
        _holdingRegisters[UnitIdAddress] = unitId;
        _coils[RunningCoilAddress] = true;
        Tick(DateTimeOffset.UtcNow, TimeSpan.Zero);
    }

    public byte UnitId { get; }

    public bool TryReadRegisters(bool input, ushort address, ushort quantity, out ushort[] values)
    {
        lock (_sync)
        {
            var source = input ? _inputRegisters : _holdingRegisters;
            if (quantity is 0 or > 125 || address + quantity > source.Length)
            {
                values = [];
                return false;
            }

            values = source.AsSpan(address, quantity).ToArray();
            return true;
        }
    }

    public bool TryReadBits(bool discrete, ushort address, ushort quantity, out bool[] values)
    {
        lock (_sync)
        {
            var source = discrete ? _discreteInputs : _coils;
            if (quantity is 0 or > 2_000 || address + quantity > source.Length)
            {
                values = [];
                return false;
            }

            values = source.AsSpan(address, quantity).ToArray();
            return true;
        }
    }

    public bool TryWriteCoils(ushort address, IReadOnlyList<bool> values)
    {
        lock (_sync)
        {
            if (address != RunningCoilAddress || values.Count != 1)
                return false;
            _coils[address] = values[0];
            return true;
        }
    }

    public bool TryWriteHoldingRegisters(ushort address, IReadOnlyList<ushort> values)
    {
        lock (_sync)
        {
            if (address != SetpointAddress || values.Count != 1)
                return false;

            var value = values[0];
            if (value is < 15 or > 35)
                return false;
            _holdingRegisters[address] = value;
            return true;
        }
    }

    public void Tick(DateTimeOffset now, TimeSpan elapsed)
    {
        lock (_sync)
        {
            var running = _coils[RunningCoilAddress];
            var seconds = now.ToUnixTimeMilliseconds() / 1000d;
            var phase = seconds / 12d + UnitId * 0.37d;
            var setpoint = _holdingRegisters[SetpointAddress];
            var temperature = setpoint + Math.Sin(phase) * 1.8d + (running ? 0 : 2.5d);
            var humidity = 45d + UnitId % 12 + Math.Cos(phase * 0.73d) * 4d;
            var voltage = 220d + Math.Sin(phase * 0.41d) * 3.5d + (UnitId % 5 - 2) * 0.4d;
            var current = running ? 0.8d + UnitId % 17 * 0.08d + Math.Abs(Math.Sin(phase)) * 0.35d : 0d;
            var activePowerKw = voltage * current * 0.92d / 1000d;
            _energyDeciKwh += Math.Max(0, activePowerKw) * elapsed.TotalHours * 10d;

            _holdingRegisters[TemperatureAddress] = unchecked((ushort)ToInt16Raw(temperature, 10d));
            _holdingRegisters[HumidityAddress] = ToUInt16Raw(humidity, 10d);
            _holdingRegisters[VoltageAddress] = ToUInt16Raw(voltage, 10d);
            _holdingRegisters[CurrentAddress] = ToUInt16Raw(current, 100d);
            _holdingRegisters[ActivePowerAddress] = ToUInt16Raw(activePowerKw, 100d);
            WriteUInt32(_holdingRegisters, EnergyAddress, checked((uint)Math.Max(0, Math.Round(_energyDeciKwh))));

            var periodicAlarm = UnitId % 25 == 0 && Math.Sin(phase / 2d) > 0.55d;
            var highTemperature = temperature >= setpoint + 4d;
            var alarmCode = highTemperature ? (ushort)1 : periodicAlarm ? (ushort)2 : (ushort)0;
            _holdingRegisters[AlarmCodeAddress] = alarmCode;
            _holdingRegisters[HeartbeatAddress]++;
            _discreteInputs[AlarmDiscreteAddress] = alarmCode != 0;

            Array.Copy(_holdingRegisters, _inputRegisters, _holdingRegisters.Length);
        }
    }

    private static short ToInt16Raw(double value, double multiplier) =>
        checked((short)Math.Round(value * multiplier, MidpointRounding.AwayFromZero));

    private static ushort ToUInt16Raw(double value, double multiplier) =>
        checked((ushort)Math.Clamp(Math.Round(value * multiplier, MidpointRounding.AwayFromZero), ushort.MinValue, ushort.MaxValue));

    private static void WriteUInt32(ushort[] registers, ushort address, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        registers[address] = BinaryPrimitives.ReadUInt16BigEndian(bytes);
        registers[address + 1] = BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]);
    }
}

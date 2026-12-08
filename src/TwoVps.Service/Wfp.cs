using System.Net;
using System.Runtime.InteropServices;
using TwoVps.Core;
using CoreAction = TwoVps.Core.FilterAction;

namespace TwoVps.Service;

/// <summary>
/// Аварийный выключатель на WFP (основа: pilot/src/Guard.cs). Свой постоянный подуровень с наивысшим весом;
/// запреты «жёсткие» (снимают право изменить решение), поэтому правило «разрешить всё» в брандмауэре
/// или у другой программы их не отменяет. Весь набор меняется одной транзакцией: момента без защиты нет.
/// На время загрузки Windows, пока не запустилась служба фильтрации, действуют фильтры загрузки: всё закрыто, кроме петли.
/// </summary>
public static class Wfp
{
    const uint Persistent = 1, BootTime = 2, ClearActionRight = 8;
    const uint Block = 0x1001, Permit = 0x1002;
    const uint FilterMissing = 0x80320003, SublayerMissing = 0x80320007;
    const uint MatchEqual = 0, MatchFlagsAllSet = 6, IsLoopback = 1;
    const uint TUInt8 = 1, TUInt16 = 2, TUInt32 = 3, TBlob = 12, TV4Mask = 0x100;
    const int MaxFilters = 512, Bank = MaxFilters / 2;

    public static readonly Guid SublayerId = new("7b3c2a55-5d1e-4c0e-9f4a-2a0f7c0d2b01");
    static readonly Guid ConnectV4 = new("c38d57d1-05a7-4c33-904f-7fbceee60e82");
    static readonly Guid ConnectV6 = new("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
    static readonly Guid AcceptV4 = new("e1cd9fe7-f4b5-4273-96c0-592e487b8650");
    static readonly Guid AcceptV6 = new("a3b42c97-9f04-4672-b87e-cee9c483257f");
    static readonly Guid OutPacketV4 = new("1e5c9fae-8a84-4135-a331-950b54229ecd");
    static readonly Guid OutPacketV6 = new("a3b3ab6b-3564-488c-9117-f34e82142763");

    static readonly Guid CondRemoteAddress = new("b235ae9a-1d64-49b8-a44c-5ff3d9095045");
    static readonly Guid CondLocalAddress = new("d9ee00de-c1ef-4617-bfe3-ffd8f5a08957");
    static readonly Guid CondProtocol = new("3971ef2b-623e-4f9a-8cb1-6e79b806b9a7");
    static readonly Guid CondLocalPort = new("0c1ba1af-5765-453f-af22-a8f791ac775b");
    static readonly Guid CondRemotePort = new("c35a604d-d22b-4e1a-91b4-68f674ee674b");
    static readonly Guid CondAppId = new("d78e1e87-8644-4ea5-9437-d809ecefc971");
    static readonly Guid CondFlags = new("632ce23b-5167-435c-86d7-e903684aa80c");

    /// <summary>
    /// Ставит набор фильтров вместо прежнего. Постоянный: переживает перезапуск службы и Windows.
    /// Новый набор ставится рядом со старым (две «полки» ключей), и только потом старый удаляется:
    /// даже внутри транзакции Windows применяет изменения по очереди, и при «сначала удалить» на стенде
    /// проскакивали пакеты, пока служба после загрузки ставила фильтры заново.
    /// </summary>
    public static void Apply(IReadOnlyList<FilterSpec> plan)
    {
        if (plan.Count + 4 > Bank) throw new ArgumentException("Слишком много фильтров.");
        CheckLayout();
        using var e = new Engine();
        e.Transaction(() =>
        {
            e.EnsureSublayer();
            var bank = e.FilterExists(Key(0)) ? 1 : 0;
            var i = bank * Bank;
            foreach (var f in plan) e.Add(Key(i++), f);
            // Фильтры загрузки: до запуска службы фильтрации закрыто всё, кроме петли.
            e.AddRaw(Key(i++), OutPacketV4, 0, Block, BootTime | ClearActionRight);
            e.AddRaw(Key(i++), OutPacketV6, 0, Block, BootTime | ClearActionRight);
            e.AddRaw(Key(i++), OutPacketV4, 15, Permit, BootTime, e.Loopback());
            e.AddRaw(Key(i++), OutPacketV6, 15, Permit, BootTime, e.Loopback());
            e.DeleteRange((1 - bank) * Bank, Bank);
        });
    }

    /// <summary>Убирает все фильтры и подуровень: обычная сеть (кнопка «Отключить», удаление программы).</summary>
    public static void Remove()
    {
        using var e = new Engine();
        e.Transaction(() =>
        {
            e.DeleteAll();
            var key = SublayerId;
            var r = FwpmSubLayerDeleteByKey0(e.Handle, ref key);
            if (r != SublayerMissing) Check(r, "удаление подуровня WFP");
        });
    }

    /// <summary>Стоит ли подуровень (то есть включена ли защита на уровне Windows).</summary>
    public static bool IsArmed()
    {
        using var e = new Engine();
        var key = SublayerId;
        var r = FwpmSubLayerGetByKey0(e.Handle, ref key, out var data);
        if (r == SublayerMissing) return false;
        Check(r, "проверка подуровня WFP");
        FwpmFreeMemory0(ref data);
        return true;
    }

    static Guid Key(int index)
    {
        var b = SublayerId.ToByteArray();
        b[14] = (byte)(index >> 8); b[15] = (byte)index;
        return new Guid(b);
    }

    static void CheckLayout()
    {
        if (IntPtr.Size != 8 || Marshal.SizeOf<Filter>() != 200 || Marshal.SizeOf<Condition>() != 40
            || Marshal.SizeOf<Session>() != 72 || Marshal.SizeOf<Sublayer>() != 72
            || Marshal.OffsetOf<Filter>(nameof(Filter.Conditions)).ToInt32() != 120
            || Marshal.OffsetOf<Filter>(nameof(Filter.Action)).ToInt32() != 128
            || Marshal.OffsetOf<Filter>(nameof(Filter.Id)).ToInt32() != 176)
            throw new InvalidOperationException("Неподдерживаемая раскладка структур WFP.");
    }

    static void Check(uint code, string what)
    {
        if (code != 0) throw new InvalidOperationException($"WFP: {what}, код 0x{code:X8}");
    }

    sealed class Engine : IDisposable
    {
        public IntPtr Handle;
        readonly List<IntPtr> hglobal = [];
        readonly List<IntPtr> apiMemory = [];

        public Engine()
        {
            var s = new Session { Display = new Display { Name = "TwoVps" }, WaitMs = 5000 };
            Check(FwpmEngineOpen0(null, 10, IntPtr.Zero, ref s, out Handle), "открытие");
        }

        public void Transaction(Action run)
        {
            Check(FwpmTransactionBegin0(Handle, 0), "начало транзакции");
            try { run(); Check(FwpmTransactionCommit0(Handle), "применение транзакции"); }
            catch { FwpmTransactionAbort0(Handle); throw; }
        }

        public void EnsureSublayer()
        {
            var key = SublayerId;
            var r = FwpmSubLayerGetByKey0(Handle, ref key, out var data);
            if (r == 0) { FwpmFreeMemory0(ref data); return; }
            if (r != SublayerMissing) Check(r, "проверка подуровня");
            var sl = new Sublayer { Key = key, Display = new Display { Name = "TwoVps", Description = "Аварийный выключатель Two-VPS" }, Flags = Persistent, Weight = 0xFFFF };
            Check(FwpmSubLayerAdd0(Handle, ref sl, IntPtr.Zero), "создание подуровня");
        }

        public void DeleteAll() => DeleteRange(0, MaxFilters);

        public void DeleteRange(int from, int count)
        {
            for (var i = from; i < from + count; i++)
            {
                var k = Key(i);
                var r = FwpmFilterDeleteByKey0(Handle, ref k);
                if (r != FilterMissing) Check(r, "удаление фильтра");
            }
        }

        public bool FilterExists(Guid key)
        {
            var r = FwpmFilterGetByKey0(Handle, ref key, out var data);
            if (r == FilterMissing) return false;
            Check(r, "проверка фильтра");
            FwpmFreeMemory0(ref data);
            return true;
        }

        public void Add(Guid key, FilterSpec f)
        {
            var layer = (f.Direction, f.V6) switch
            {
                (FilterDirection.Outbound, false) => ConnectV4,
                (FilterDirection.Outbound, true) => ConnectV6,
                (FilterDirection.Inbound, false) => AcceptV4,
                _ => AcceptV6,
            };
            var c = new List<Condition>();
            if (f.Loopback) c.Add(Loopback());
            if (f.AppPath is not null) c.Add(AppId(f.AppPath));
            if (f.Remote is { } net) c.Add(V4Mask(CondRemoteAddress, net));
            if (f.Local is { } local) c.Add(Num(CondLocalAddress, TUInt32, V4(local)));
            if (f.Protocol is { } p) c.Add(Num(CondProtocol, TUInt8, (uint)p));
            if (f.RemotePort is { } rp) c.Add(Num(CondRemotePort, TUInt16, (uint)rp));
            if (f.LocalPort is { } lp) c.Add(Num(CondLocalPort, TUInt16, (uint)lp));
            var block = f.Action == CoreAction.Block;
            AddRaw(key, layer, FilterPlan.Weight(f), block ? Block : Permit, Persistent | (block ? ClearActionRight : 0), [.. c]);
        }

        public void AddRaw(Guid key, Guid layer, byte weight, uint action, uint flags, params Condition[] conds)
        {
            var width = Marshal.SizeOf<Condition>();
            var items = IntPtr.Zero;
            try
            {
                if (conds.Length > 0)
                {
                    items = Marshal.AllocHGlobal(width * conds.Length);
                    for (var i = 0; i < conds.Length; i++) Marshal.StructureToPtr(conds[i], items + width * i, false);
                }
                var filter = new Filter
                {
                    Key = key, Display = new Display { Name = "TwoVps" }, Flags = flags, Layer = layer, Sublayer = SublayerId,
                    Weight = new Value { Type = TUInt8, Data = weight }, ConditionCount = (uint)conds.Length, Conditions = items,
                    Action = new FwpAction { Type = action },
                };
                Check(FwpmFilterAdd0(Handle, ref filter, IntPtr.Zero, out _), "добавление фильтра");
            }
            finally { if (items != IntPtr.Zero) Marshal.FreeHGlobal(items); }
        }

        public Condition Loopback() => new() { Key = CondFlags, Match = MatchFlagsAllSet, Value = new Value { Type = TUInt32, Data = (nint)IsLoopback } };

        static Condition Num(Guid key, uint type, uint value) => new() { Key = key, Match = MatchEqual, Value = new Value { Type = type, Data = (nint)value } };

        Condition V4Mask(Guid key, IPNetwork net)
        {
            var mask = net.PrefixLength == 0 ? 0u : uint.MaxValue << (32 - net.PrefixLength);
            var p = Alloc(8);
            Marshal.WriteInt32(p, unchecked((int)V4(net.BaseAddress)));
            Marshal.WriteInt32(p + 4, unchecked((int)mask));
            return new() { Key = key, Match = MatchEqual, Value = new Value { Type = TV4Mask, Data = p } };
        }

        Condition AppId(string path)
        {
            Check(FwpmGetAppIdFromFileName0(path, out var blob), $"идентификатор программы {Path.GetFileName(path)}");
            apiMemory.Add(blob);
            return new() { Key = CondAppId, Match = MatchEqual, Value = new Value { Type = TBlob, Data = blob } };
        }

        static uint V4(IPAddress ip)
        {
            var b = ip.GetAddressBytes();
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        IntPtr Alloc(int n) { var p = Marshal.AllocHGlobal(n); hglobal.Add(p); return p; }

        public void Dispose()
        {
            foreach (var p in hglobal) Marshal.FreeHGlobal(p);
            foreach (var p in apiMemory) { var v = p; FwpmFreeMemory0(ref v); }
            hglobal.Clear(); apiMemory.Clear();
            if (Handle != IntPtr.Zero) { FwpmEngineClose0(Handle); Handle = IntPtr.Zero; }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Display { public string Name, Description; }
    [StructLayout(LayoutKind.Sequential)] struct Blob { public uint Size; public IntPtr Data; }
    [StructLayout(LayoutKind.Sequential)] struct Value { public uint Type; public IntPtr Data; }
    [StructLayout(LayoutKind.Sequential)] struct Condition { public Guid Key; public uint Match; public Value Value; }
    [StructLayout(LayoutKind.Sequential)] struct FwpAction { public uint Type; public Guid Target; }
    [StructLayout(LayoutKind.Sequential)] struct RawContext { public ulong Low, High; }
    [StructLayout(LayoutKind.Sequential)]
    struct Filter
    {
        public Guid Key; public Display Display; public uint Flags; public IntPtr Provider; public Blob ProviderData;
        public Guid Layer, Sublayer; public Value Weight; public uint ConditionCount; public IntPtr Conditions;
        public FwpAction Action; public RawContext Context; public IntPtr Reserved; public ulong Id; public Value EffectiveWeight;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Sublayer { public Guid Key; public Display Display; public uint Flags; public IntPtr Provider; public Blob ProviderData; public ushort Weight; }
    [StructLayout(LayoutKind.Sequential)]
    struct Session { public Guid Key; public Display Display; public uint Flags, WaitMs, ProcessId; public IntPtr Sid, UserName; public int KernelMode; }

    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint FwpmEngineOpen0(string? server, uint auth, IntPtr identity, ref Session session, out IntPtr handle);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmEngineClose0(IntPtr handle);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmTransactionBegin0(IntPtr handle, uint flags);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmTransactionCommit0(IntPtr handle);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmTransactionAbort0(IntPtr handle);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmFilterAdd0(IntPtr handle, ref Filter filter, IntPtr security, out ulong id);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmFilterDeleteByKey0(IntPtr handle, ref Guid key);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmFilterGetByKey0(IntPtr handle, ref Guid key, out IntPtr filter);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmSubLayerAdd0(IntPtr handle, ref Sublayer layer, IntPtr security);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmSubLayerGetByKey0(IntPtr handle, ref Guid key, out IntPtr layer);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmSubLayerDeleteByKey0(IntPtr handle, ref Guid key);
    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint FwpmGetAppIdFromFileName0(string path, out IntPtr app);
    [DllImport("fwpuclnt.dll")] static extern void FwpmFreeMemory0(ref IntPtr data);
}

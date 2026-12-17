using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using Microsoft.Win32;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class NativeAp
{
    [DllImport("RaAPAPI.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int MTK_AP_Init(IntPtr hWnd, IntPtr pSetting);

    [DllImport("RaAPAPI.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int MTK_AP_AutoSelectAdapter();

    [DllImport("RaAPAPI.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int MTK_AP_SetAPSetting(IntPtr pSetting);

    [DllImport("RaAPAPI.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int MTK_AP_Run();

    [DllImport("RaAPAPI.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern void MTK_AP_Stop();

    [DllImport("RaAPAPI.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int MTK_AP_UnInit();
    [DllImport("RaAPAPI.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int RAAP_QueryMacTableNOT_11N(IntPtr pTable);
    [DllImport("RaAPAPI.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int MTK_AP_WriteStaAccessInternetFlag(byte[] mac, int flag);
    [DllImport("iphlpapi.dll")]
    public static extern int GetIpNetTable(IntPtr pIpNetTable, ref int pdwSize, bool bOrder);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
    [DllImport("wlanapi.dll")]
    public static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);
    [DllImport("wlanapi.dll")]
    public static extern int WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);
    [DllImport("wlanapi.dll")]
    public static extern int WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr interfaceList);
    [DllImport("wlanapi.dll")]
    public static extern int WlanDisconnect(IntPtr clientHandle, ref Guid interfaceGuid, IntPtr reserved);
    [DllImport("wlanapi.dll")]
    public static extern void WlanFreeMemory(IntPtr memory);
}

class ApController
{
    private IntPtr setting = IntPtr.Zero;
    private bool running = false;
    private bool initialized = false;

    public bool IsRunning { get { return running; } }
    public string LastError { get; set; }

    private static void WriteInt(byte[] b, int offset, int value)
    {
        BitConverter.GetBytes(value).CopyTo(b, offset);
    }

    private static void WriteStr(byte[] b, int offset, string value, int max)
    {
        // SSID and WPA passphrase are UTF-8 on the wire (lengths are validated by the caller).
        byte[] a = Encoding.UTF8.GetBytes(value == null ? "" : value);
        int n = Math.Min(a.Length, max - 1);
        Array.Copy(a, 0, b, offset, n);
    }

    private static IntPtr BuildSetting(string ssid, string psk, int channel)
    {
        byte[] b = new byte[0x270];
        bool open = string.IsNullOrEmpty(psk);
        // mask: SSID | Channel | Auth | PSK (empty PSK clears old key in open mode)
        WriteInt(b, 0x00, 0x0F);
        WriteStr(b, 0x04, ssid, 32);
        WriteInt(b, 0x24, channel);
        // enumAuthenMode: 9 = WPA2-PSK; 0 falls to the driver's OPEN default
        WriteInt(b, 0x28, open ? 0 : 9);
        WriteStr(b, 0x2C, psk, 64);
        b[0x70] = 0;
        IntPtr p = Marshal.AllocHGlobal(b.Length);
        Marshal.Copy(b, 0, p, b.Length);
        return p;
    }

    private static bool DisconnectWlanAdapter(string adapterDesc)
    {
        uint ver; IntPtr h = IntPtr.Zero;
        if (NativeAp.WlanOpenHandle(2, IntPtr.Zero, out ver, out h) != 0) return false;
        IntPtr list = IntPtr.Zero;
        try
        {
            if (NativeAp.WlanEnumInterfaces(h, IntPtr.Zero, out list) != 0) return false;
            int n = Marshal.ReadInt32(list, 0);
            if (n < 0 || n > 64) n = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                int off = 8;
                for (int i = 0; i < n; i++)
                {
                    Guid g = (Guid)Marshal.PtrToStructure((IntPtr)(list.ToInt64() + off), typeof(Guid));
                    string desc = Marshal.PtrToStringUni((IntPtr)(list.ToInt64() + off + 16), 256);
                    bool hit = pass == 0
                        ? (!string.IsNullOrEmpty(adapterDesc) && desc != null && desc.IndexOf(adapterDesc, StringComparison.OrdinalIgnoreCase) >= 0)
                        : (desc != null && desc.IndexOf("802.11n USB", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (hit)
                    {
                        int rc = NativeAp.WlanDisconnect(h, ref g, IntPtr.Zero);
                        AppLog.Write("WlanDisconnect desc=" + (desc ?? "").TrimEnd('\0') + " rc=" + rc);
                        return true;
                    }
                    off += 532;
                }
            }
            return false;
        }
        catch { return false; }
        finally
        {
            if (list != IntPtr.Zero) { try { NativeAp.WlanFreeMemory(list); } catch { } }
            try { NativeAp.WlanCloseHandle(h, IntPtr.Zero); } catch { }
        }
    }

    public bool Start(string ssid, string psk, int channel, IntPtr hwnd, string adapterDesc)
    {
        Stop();
        LastError = "";
        setting = BuildSetting(ssid, psk, channel);

        int rc = NativeAp.MTK_AP_Init(hwnd, setting);
        if (rc != 1) { LastError = "MTK_AP_Init = " + rc; return false; }
        initialized = true;

        rc = NativeAp.MTK_AP_AutoSelectAdapter();
        if (rc != 1) { LastError = "MTK_AP_AutoSelectAdapter = " + rc; return false; }

        rc = NativeAp.MTK_AP_SetAPSetting(setting);
        if (rc != 1) { LastError = "MTK_AP_SetAPSetting = " + rc; return false; }

        // SetAPSetting starts a Native WiFi connect on the AP adapter; MTK_AP_Run then
        // stalls ~9s waiting for that profile to be removed before switching to AP mode.
        // Cancelling the pending connection first cuts Run to under 1s.
        DisconnectWlanAdapter(adapterDesc);
        Thread.Sleep(200);

        rc = NativeAp.MTK_AP_Run();
        // -29 means MediaTek's own ICS step failed. The AP itself is up;
        // we share the internet with Windows ICS instead, so this is expected.
        if (rc != 1 && rc != -29)
        {
            LastError = "MTK_AP_Run = " + rc;
            return false;
        }

        running = true;
        return true;
    }

    public void Stop()
    {
        if (running)
        {
            try { NativeAp.MTK_AP_Stop(); } catch { }
            running = false;
        }
        if (initialized)
        {
            try { NativeAp.MTK_AP_UnInit(); } catch { }
            initialized = false;
        }
        if (setting != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(setting);
            setting = IntPtr.Zero;
        }
    }
}

class IcsConnection
{
    public string Name;
    public string DeviceName;
    public int Status;
    public object Conn;

    public override string ToString()
    {
        if (string.IsNullOrEmpty(DeviceName)) return Name;
        return Name + "  -  " + DeviceName;
    }
}

class IcsManager
{
    private dynamic sm;

    public static void EnsureService(string name)
    {
        try
        {
            using (ServiceController sc = new ServiceController(name))
            {
                if (sc.Status != ServiceControllerStatus.Running)
                {
                    try { sc.Start(); } catch { }
                    try { sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(5)); } catch { }
                }
            }
        }
        catch { }
    }

    public IcsManager()
    {
        Type t = Type.GetTypeFromProgID("HNetCfg.HNetShare");
        if (t == null) throw new Exception("HNetCfg.HNetShare 不可用");
        sm = Activator.CreateInstance(t);
    }

    public List<IcsConnection> List()
    {
        List<IcsConnection> list = new List<IcsConnection>();
        try
        {
            foreach (dynamic c in sm.EnumEveryConnection)
            {
                try
                {
                    dynamic p = sm.NetConnectionProps(c);
                    IcsConnection x = new IcsConnection();
                    x.Name = (string)p.Name;
                    try { x.DeviceName = (string)p.DeviceName; } catch { x.DeviceName = ""; }
                    x.Status = (int)p.Status;
                    x.Conn = (object)c;
                    list.Add(x);
                }
                catch { }
            }
        }
        catch { }
        return list;
    }

    public void Disable(IcsConnection a, IcsConnection b)
    {
        if (a != null)
        {
            try
            {
                dynamic pc = sm.INetSharingConfigurationForINetConnection(a.Conn);
                if ((bool)pc.SharingEnabled) pc.DisableSharing();
            }
            catch { }
        }
        if (b != null)
        {
            try
            {
                dynamic qc = sm.INetSharingConfigurationForINetConnection(b.Conn);
                if ((bool)qc.SharingEnabled) qc.DisableSharing();
            }
            catch { }
        }
    }
}

class DhcpLease
{
    public string Mac;
    public IPAddress Ip;
    public DateTime Expires;
    public string Host;
}

class DhcpServer
{
    private readonly IPAddress server;
    private readonly IPAddress gateway;
    private readonly IPAddress[] dns;
    private static readonly TimeSpan BlockDuration = TimeSpan.FromMinutes(30);
    private const int MaxDeclinesPerWindow = 3;
    private readonly Dictionary<string, DhcpLease> leases = new Dictionary<string, DhcpLease>();
    private readonly Dictionary<string, DateTime> blocked = new Dictionary<string, DateTime>();
    private readonly Dictionary<string, List<DateTime>> declineHistory = new Dictionary<string, List<DateTime>>();
    private readonly object sync = new object();
    private Socket sock;
    private Socket sendSock;
    private Thread thread;
    private volatile bool running;
    private int nextOctet = 2;

    // Set by the UI: returns false for devices still pending confirmation or denied.
    public Func<string, bool> Authorized;
    // Reports an unapproved client's requested IP so the UI can block it at the forwarding layer.
    public Action<string, string> OnClientIp;

    public DhcpServer(IPAddress server, IPAddress gateway, IPAddress[] dns)
    {
        this.server = server;
        this.gateway = gateway;
        this.dns = dns;
    }

    public void Start()
    {
        sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        sock.EnableBroadcast = true;
        sock.Bind(new IPEndPoint(IPAddress.Any, 67));

        running = true;
        thread = new Thread(Loop);
        thread.IsBackground = true;
        thread.Start();
        Log("DHCP started on " + sock.LocalEndPoint);
    }

    public void Stop()
    {
        running = false;
        try { if (sock != null) sock.Close(); } catch { }
        try { if (sendSock != null && sendSock != sock) sendSock.Close(); } catch { }
        try { if (thread != null) thread.Join(1500); } catch { }
        Log("DHCP stopped");
    }

    public List<DhcpLease> Snapshot()
    {
        lock (sync)
        {
            Cleanup();
            return new List<DhcpLease>(leases.Values);
        }
    }

    private static void Log(string s)
    {
        try
        {
            string path = Path.Combine(Application.StartupPath, "dhcp.log");
            AppLog.RotateIfNeeded(path);
            File.AppendAllText(path,
                DateTime.Now.ToString("HH:mm:ss ") + s + "\r\n", Encoding.UTF8);
        }
        catch { }
    }

    private static uint ReadU32(byte[] b, int o)
    {
        return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3];
    }

    private static ushort ReadU16(byte[] b, int o)
    {
        return (ushort)((b[o] << 8) | b[o + 1]);
    }

    private static byte[] U32(uint v)
    {
        return new byte[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
    }

    private static string Hex(byte[] b, int o, int n)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < n; i++) { if (i > 0) sb.Append('-'); sb.Append(b[o + i].ToString("X2")); }
        return sb.ToString();
    }

    private static byte[] GetOption(byte[] b, int len, byte code)
    {
        int i = 240;
        while (i < len)
        {
            byte c = b[i];
            if (c == 0) { i++; continue; }
            if (c == 255) break;
            if (i + 1 >= len) break;
            int l = b[i + 1];
            if (i + 2 + l > len) break;
            if (c == code)
            {
                byte[] v = new byte[l];
                Array.Copy(b, i + 2, v, 0, l);
                return v;
            }
            i += 2 + l;
        }
        return null;
    }

    private static int AddOption(byte[] b, int o, byte code, byte[] value)
    {
        b[o++] = code;
        b[o++] = (byte)value.Length;
        Array.Copy(value, 0, b, o, value.Length);
        return o + value.Length;
    }

    private void Loop()
    {
        byte[] buf = new byte[2048];
        EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
        while (running)
        {
            try
            {
                int n = sock.ReceiveFrom(buf, ref remote);
                try { Handle(buf, n); } catch (Exception ex) { Log("handle error: " + ex.Message); }
            }
            catch (SocketException)
            {
                if (!running) break;
            }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex) { if (running) Log("recv error: " + ex.Message); }
        }
    }

    private void Cleanup()
    {
        DateTime now = DateTime.Now;
        List<string> dead = new List<string>();
        foreach (KeyValuePair<string, DhcpLease> kv in leases)
            if (kv.Value.Expires < now) dead.Add(kv.Key);
        foreach (string k in dead) leases.Remove(k);
        dead.Clear();
        foreach (KeyValuePair<string, DateTime> kv in blocked)
            if (kv.Value <= now) dead.Add(kv.Key);
        foreach (string k in dead) blocked.Remove(k);
        List<string> emptyDecline = new List<string>();
        foreach (KeyValuePair<string, List<DateTime>> kv in declineHistory)
        {
            List<DateTime> times = kv.Value;
            times.RemoveAll(delegate(DateTime t) { return now - t > BlockDuration; });
            if (times.Count == 0) emptyDecline.Add(kv.Key);
        }
        foreach (string k in emptyDecline) declineHistory.Remove(k);
    }

    private bool IsBlocked(IPAddress ip)
    {
        return ip != null && blocked.ContainsKey(ip.ToString());
    }

    private bool InPool(IPAddress ip)
    {
        byte[] a = ip.GetAddressBytes();
        byte[] s = server.GetAddressBytes();
        return a[0] == s[0] && a[1] == s[1] && a[2] == s[2] && a[3] >= 2 && a[3] <= 254;
    }

    private bool OwnedByOther(IPAddress ip, string mac)
    {
        foreach (KeyValuePair<string, DhcpLease> kv in leases)
            if (kv.Key != mac && kv.Value.Ip.Equals(ip)) return true;
        return false;
    }

    private DhcpLease GetOrCreate(string mac, IPAddress requested, string host)
    {
        Func<string, bool> auth = Authorized;
        if (auth != null && !auth(mac)) return null;
        lock (sync)
        {
            Cleanup();
            DhcpLease cur;
            if (leases.TryGetValue(mac, out cur))
            {
                if (requested != null && !requested.Equals(cur.Ip) && InPool(requested) && !OwnedByOther(requested, mac))
                {
                    cur.Ip = requested;
                    Log("lease moved " + mac + " -> " + requested);
                }
                cur.Expires = DateTime.Now.AddHours(24);
                if (!string.IsNullOrEmpty(host)) cur.Host = host;
                return cur;
            }

            IPAddress ip = null;
            if (requested != null && InPool(requested) && !OwnedByOther(requested, mac) && !IsBlocked(requested))
                ip = requested;
            if (ip == null)
            {
                for (int i = 0; i < 253; i++)
                {
                    int oct = nextOctet;
                    nextOctet++;
                    if (nextOctet > 254) nextOctet = 2;
                    byte[] cand = server.GetAddressBytes();
                    cand[3] = (byte)oct;
                    IPAddress test = new IPAddress(cand);
                    if (IsBlocked(test) || OwnedByOther(test, mac)) continue;
                    ip = test;
                    break;
                }
            }
            if (ip == null) return null;

            DhcpLease lease = new DhcpLease();
            lease.Mac = mac;
            lease.Ip = ip;
            lease.Expires = DateTime.Now.AddHours(24);
            lease.Host = host == null ? "" : host;
            leases[mac] = lease;
            Log("lease " + mac + " -> " + ip + " host=" + lease.Host);
            return lease;
        }
    }

    private void Remove(string mac)
    {
        lock (sync)
        {
            DhcpLease l;
            if (leases.TryGetValue(mac, out l))
            {
                leases.Remove(mac);
                Log("release " + mac + " " + l.Ip);
            }
        }
    }

    private void Handle(byte[] b, int len)
    {
        if (len < 240 || b[0] != 1) return;
        int hlen = b[2];
        if (hlen < 1 || hlen > 16) return;
        string mac = Hex(b, 28, hlen);
        byte[] mt = GetOption(b, len, 53);
        if (mt == null || mt.Length != 1) return;
        byte msg = mt[0];

        IPAddress requested = null;
        byte[] ipOpt = GetOption(b, len, 50);
        if (ipOpt != null && ipOpt.Length == 4) requested = new IPAddress(ipOpt);
        if (requested == null)
        {
            uint ci = ReadU32(b, 12);
            if (ci != 0) requested = new IPAddress(U32(ci));
        }
        string host = "";
        byte[] hostOpt = GetOption(b, len, 12);
        if (hostOpt != null && hostOpt.Length > 0)
        {
            try { host = Encoding.UTF8.GetString(hostOpt).Trim('\0', ' '); } catch { }
        }

        Log("msg " + msg + " " + mac + " requested=" + (requested == null ? "-" : requested.ToString()) + " host=" + host);

        Func<string, bool> auth = Authorized;
        if (auth != null && !auth(mac))
        {
            if (msg == 1 || msg == 3)
            {
                if (requested != null && InPool(requested))
                {
                    Action<string, string> cb = OnClientIp;
                    if (cb != null) { try { cb(mac, requested.ToString()); } catch { } }
                }
                if (msg == 3) Send(b, 6, IPAddress.Any, true);
                Log("reject " + mac + " msg=" + msg + " requested=" + (requested == null ? "-" : requested.ToString()));
            }
            return;
        }

        if (msg == 1)
        {
            DhcpLease offer = GetOrCreate(mac, requested, host);
            if (offer != null) Send(b, 2, offer.Ip, false);
            return;
        }
        if (msg == 3)
        {
            DhcpLease ack = GetOrCreate(mac, requested, host);
            if (ack != null) Send(b, 5, ack.Ip, false);
            else { Log("nak " + mac + " requested " + requested); Send(b, 6, IPAddress.Any, true); }
            return;
        }
        if (msg == 4)
        {
            bool accepted = false;
            if (requested != null)
            {
                DateTime now = DateTime.Now;
                lock (sync)
                {
                    Cleanup();
                    DhcpLease l;
                    // Only honor DECLINE for an IP this MAC actually holds, and rate-limit it.
                    if (leases.TryGetValue(mac, out l) && l.Ip.Equals(requested) && InPool(requested))
                    {
                        List<DateTime> hist;
                        if (!declineHistory.TryGetValue(mac, out hist)) { hist = new List<DateTime>(); declineHistory[mac] = hist; }
                        if (hist.Count < MaxDeclinesPerWindow)
                        {
                            blocked[requested.ToString()] = now + BlockDuration;
                            hist.Add(now);
                            leases.Remove(mac);
                            accepted = true;
                        }
                    }
                }
            }
            if (accepted) Log("decline " + mac + " " + requested + " blocked");
            else Log("decline ignored " + mac + " " + requested);
            return;
        }
        if (msg == 7) { Remove(mac); return; }
        if (msg == 8) { Send(b, 5, IPAddress.Any, false); return; }
    }

    private void EnsureSendSocket()
    {
        if (sendSock != null) return;
        try
        {
            Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            s.EnableBroadcast = true;
            s.Bind(new IPEndPoint(server, 67));
            sendSock = s;
            Log("send socket bound " + server);
        }
        catch (Exception ex)
        {
            Log("send socket bind failed: " + ex.Message + ", will retry");
        }
    }

    private void Send(byte[] req, byte msgType, IPAddress yiaddr, bool broadcast)
    {
        EnsureSendSocket();
        byte[] rep = new byte[576];
        Array.Copy(req, 0, rep, 0, 240);
        rep[0] = 2;
        Array.Clear(rep, 12, 4);
        byte[] y = yiaddr.GetAddressBytes();
        Array.Copy(y, 0, rep, 16, 4);
        Array.Copy(server.GetAddressBytes(), 0, rep, 20, 4);

        int o = 240;
        o = AddOption(rep, o, 53, new byte[] { msgType });
        o = AddOption(rep, o, 54, server.GetAddressBytes());
        if (msgType != 6)
        {
            o = AddOption(rep, o, 51, U32(86400));
            o = AddOption(rep, o, 58, U32(43200));
            o = AddOption(rep, o, 59, U32(75600));
            o = AddOption(rep, o, 1, new byte[] { 255, 255, 255, 0 });
            o = AddOption(rep, o, 3, gateway.GetAddressBytes());
            o = AddOption(rep, o, 28, new byte[] { 192, 168, 137, 255 });
            List<byte> dnsBytes = new List<byte>();
            foreach (IPAddress d in dns)
                if (!d.Equals(IPAddress.Any)) dnsBytes.AddRange(d.GetAddressBytes());
            if (dnsBytes.Count > 0) o = AddOption(rep, o, 6, dnsBytes.ToArray());
        }
        rep[o++] = 255;
        int outLen = Math.Max(300, o);
        byte[] outBuf = new byte[outLen];
        Array.Copy(rep, outBuf, o);

        IPAddress dst;
        int port = 68;
        uint gi = ReadU32(req, 24);
        if (gi != 0) { dst = new IPAddress(U32(gi)); port = 67; }
        else if (broadcast || (ReadU16(req, 10) & 0x8000) != 0 || ReadU32(req, 12) == 0)
            dst = IPAddress.Broadcast;
        else
        {
            byte[] ci = new byte[4];
            Array.Copy(req, 12, ci, 0, 4);
            dst = new IPAddress(ci);
        }

        try { (sendSock != null ? sendSock : sock).SendTo(outBuf, new IPEndPoint(dst, port)); }
        catch (Exception ex) { Log("send error: " + ex.Message); }
    }
}

class NetMeter
{
    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern IntPtr WinDivertOpen(string filter, int layer, short priority, ulong flags);
    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern bool WinDivertRecv(IntPtr handle, byte[] packet, uint packetLen, out uint recvLen, IntPtr addr);
    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern bool WinDivertClose(IntPtr handle);
    [DllImport("advapi32.dll", CallingConvention = CallingConvention.StdCall, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManager(string machineName, string databaseName, uint desiredAccess);
    [DllImport("advapi32.dll", CallingConvention = CallingConvention.StdCall, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenService(IntPtr scManager, string serviceName, uint desiredAccess);
    [DllImport("advapi32.dll", CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    private static extern bool DeleteService(IntPtr service);
    [DllImport("advapi32.dll", CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    private class Counters
    {
        public long Up;
        public long Down;
    }

    private readonly object sync = new object();
    private readonly Dictionary<string, Counters> net = new Dictionary<string, Counters>();
    private readonly Dictionary<string, Counters> forward = new Dictionary<string, Counters>();
    private IntPtr hNet = IntPtr.Zero;
    private IntPtr hFwd = IntPtr.Zero;
    private Thread tNet;
    private Thread tFwd;
    private volatile bool running;

    public string Error = "";
    public bool Available { get { return hNet != IntPtr.Zero || hFwd != IntPtr.Zero; } }

    private static string WinDivertDriverPath()
    {
        string sysName = Environment.Is64BitOperatingSystem ? "WinDivert64.sys" : "WinDivert32.sys";
        return Path.Combine(Application.StartupPath, sysName);
    }

    private static bool WinDivertServiceMatches(string want)
    {
        try
        {
            using (RegistryKey rk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\WinDivert", false))
            {
                if (rk == null) return true; // not installed yet; WinDivert will install from this directory.
                string cur = rk.GetValue("ImagePath") as string;
                if (string.Equals(cur, want, StringComparison.OrdinalIgnoreCase)) return true;
                AppLog.Write("WinDivert path mismatch cur=" + cur + " -> " + want);
                return false;
            }
        }
        catch { return true; }
    }

    private static void RemoveWinDivertService()
    {
        try
        {
            using (ServiceController sc = new ServiceController("WinDivert"))
            {
                if (sc.Status != ServiceControllerStatus.Stopped && sc.Status != ServiceControllerStatus.StopPending)
                {
                    try { sc.Stop(); sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(3)); } catch { }
                }
            }
        }
        catch { }
        IntPtr scm = OpenSCManager(null, null, 0x0001);
        if (scm == IntPtr.Zero) { AppLog.Write("WinDivert scm open failed " + Marshal.GetLastWin32Error()); return; }
        try
        {
            IntPtr svc = OpenService(scm, "WinDivert", 0x00010000);
            if (svc == IntPtr.Zero) { AppLog.Write("WinDivert service open failed " + Marshal.GetLastWin32Error()); return; }
            try
            {
                bool ok = DeleteService(svc);
                AppLog.Write("WinDivert service deleted ok=" + ok + " err=" + (ok ? 0 : Marshal.GetLastWin32Error()));
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    private IntPtr OpenWinDivert(string filter, int layer)
    {
        string want = @"\??\" + WinDivertDriverPath();
        if (!WinDivertServiceMatches(want)) RemoveWinDivertService();
        IntPtr h = WinDivertOpen(filter, layer, 0, 1);
        if (h == (IntPtr)(-1))
        {
            int err = Marshal.GetLastWin32Error();
            AppLog.Write("WinDivert open failed layer=" + layer + " err=" + err + ", reinstalling service");
            RemoveWinDivertService();
            h = WinDivertOpen(filter, layer, 0, 1);
            if (h == (IntPtr)(-1))
            {
                err = Marshal.GetLastWin32Error();
                AppLog.Write("WinDivert open retry failed layer=" + layer + " err=" + err);
                h = IntPtr.Zero;
            }
        }
        return h;
    }

    public void Start()
    {
        hNet = OpenWinDivert("ip", 0);
        if (hNet == IntPtr.Zero) Error = "WinDivert network: " + Marshal.GetLastWin32Error();
        hFwd = OpenWinDivert("ip", 1);
        if (hFwd == IntPtr.Zero) Error += " forward: " + Marshal.GetLastWin32Error();
        running = true;
        if (hNet != IntPtr.Zero) { tNet = new Thread(delegate() { Loop(hNet, net); }); tNet.IsBackground = true; tNet.Start(); }
        if (hFwd != IntPtr.Zero) { tFwd = new Thread(delegate() { Loop(hFwd, forward); }); tFwd.IsBackground = true; tFwd.Start(); }
    }

    public void Stop()
    {
        running = false;
        try { if (hNet != IntPtr.Zero) WinDivertClose(hNet); } catch { }
        try { if (hFwd != IntPtr.Zero) WinDivertClose(hFwd); } catch { }
        hNet = IntPtr.Zero; hFwd = IntPtr.Zero;
    }

    private static bool IsClient(byte[] p, int o)
    {
        return p[o] == 192 && p[o + 1] == 168 && p[o + 2] == 137 && p[o + 3] >= 2 && p[o + 3] <= 254;
    }

    private void Loop(IntPtr handle, Dictionary<string, Counters> table)
    {
        byte[] buf = new byte[65535];
        // WinDivert 2.x WINDIVERT_ADDRESS is 80 bytes; leave headroom.
        IntPtr addr = Marshal.AllocHGlobal(128);
        try
        {
            while (running)
            {
                uint len;
                if (!WinDivertRecv(handle, buf, (uint)buf.Length, out len, addr)) break;
                if (len < 20 || (buf[0] >> 4) != 4) continue;
                int ihl = (buf[0] & 0x0F) * 4;
                if (ihl < 20 || len < ihl) continue;
                int total = (buf[2] << 8) | buf[3];
                if (total <= 0) continue;
                bool sc = IsClient(buf, 12);
                bool dc = IsClient(buf, 16);
                if (sc == dc) continue;
                string ip = sc
                    ? buf[12] + "." + buf[13] + "." + buf[14] + "." + buf[15]
                    : buf[16] + "." + buf[17] + "." + buf[18] + "." + buf[19];
                lock (sync)
                {
                    Counters c;
                    if (!table.TryGetValue(ip, out c)) { c = new Counters(); table[ip] = c; }
                    if (sc) c.Up += total; else c.Down += total;
                }
            }
        }
        catch { }
        finally { Marshal.FreeHGlobal(addr); }
    }

    public Dictionary<string, long[]> Snapshot()
    {
        Dictionary<string, long[]> result = new Dictionary<string, long[]>();
        lock (sync)
        {
            bool useFwd = false;
            foreach (Counters c in forward.Values) if (c.Up > 0 || c.Down > 0) { useFwd = true; break; }
            Dictionary<string, Counters> src = useFwd ? forward : net;
            foreach (KeyValuePair<string, Counters> kv in src)
                result[kv.Key] = new long[] { kv.Value.Up, kv.Value.Down };
        }
        return result;
    }
}

class ClientBlocker
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FwpmSession0
    {
        public Guid sessionKey;
        public IntPtr displayName;
        public IntPtr displayDescription;
        public uint flags;
        public uint txnWaitTimeoutInMSec;
        public uint processId;
        public IntPtr sid;
        public IntPtr username;
        [MarshalAs(UnmanagedType.Bool)] public bool kernelMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FwpmSubLayer0
    {
        public Guid subLayerKey;
        public IntPtr displayName;
        public IntPtr displayDescription;
        public uint flags;
        public IntPtr providerKey;
        public uint providerDataSize;
        public IntPtr providerDataData;
        public ushort weight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FwpValue0
    {
        public uint type;
        public IntPtr value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FwpmFilterCondition0
    {
        public Guid fieldKey;
        public uint matchType;
        public FwpValue0 conditionValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FwpmAction0
    {
        public uint type;
        public Guid filterType;
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Filter0Context
    {
        [FieldOffset(0)] public ulong rawContext;
        [FieldOffset(0)] public Guid providerContextKey;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FwpmFilter0
    {
        public Guid filterKey;
        public IntPtr displayName;
        public IntPtr displayDescription;
        public uint flags;
        public IntPtr providerKey;
        public uint providerDataSize;
        public IntPtr providerDataData;
        public Guid layerKey;
        public Guid subLayerKey;
        public FwpValue0 weight;
        public uint numFilterConditions;
        public IntPtr filterConditions;
        public FwpmAction0 action;
        public Filter0Context context;
        public IntPtr reserved;
        public ulong filterId;
        public FwpValue0 effectiveWeight;
    }

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmEngineOpen0(IntPtr serverName, uint authnService, IntPtr authIdentity, ref FwpmSession0 session, out IntPtr engineHandle);
    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmSubLayerAdd0(IntPtr engineHandle, ref FwpmSubLayer0 subLayer, IntPtr sd);
    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmFilterAdd0(IntPtr engineHandle, ref FwpmFilter0 filter, IntPtr sd, out ulong id);
    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmFilterDeleteById0(IntPtr engineHandle, ulong id);
    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmEngineClose0(IntPtr engineHandle);

    private static readonly Guid SubLayerKey = new Guid("7c9e6679-7425-40de-944b-e07fc1f90ae7");
    private static readonly Guid LayerIpForwardV4 = new Guid("a82acc24-4ee1-4ee1-b465-fd1d25cb10a4");
    private static readonly Guid CondIpSourceAddress = new Guid("ae96897e-2e94-4bc9-b313-b27ee80e574d");
    private static readonly Guid CondIpDestinationAddress = new Guid("2d79133b-b390-45c6-8699-acaceaafed33");
    private static readonly Guid BlockFilterType = new Guid("a5b2c3d4-1111-2222-3333-444455556666");

    private IntPtr engine = IntPtr.Zero;
    private IntPtr namePtr = IntPtr.Zero;
    private IntPtr descPtr = IntPtr.Zero;
    private bool ready;
    private readonly object sync = new object();
    private readonly Dictionary<string, List<ulong>> filters = new Dictionary<string, List<ulong>>();

    public ClientBlocker()
    {
        namePtr = Marshal.StringToHGlobalUni("360WiFi3Shell Block");
        descPtr = Marshal.StringToHGlobalUni("Block unconfirmed or denied clients");
        try
        {
            FwpmSession0 session = new FwpmSession0();
            session.sessionKey = Guid.NewGuid();
            session.flags = 1; // FWPM_SESSION_FLAG_DYNAMIC: filters go away when the process exits
            uint hr = FwpmEngineOpen0(IntPtr.Zero, 10, IntPtr.Zero, ref session, out engine);
            if (hr != 0)
            {
                engine = IntPtr.Zero;
                AppLog.Write("WFP open failed hr=0x" + hr.ToString("X8"));
                return;
            }
            FwpmSubLayer0 sub = new FwpmSubLayer0();
            sub.subLayerKey = SubLayerKey;
            sub.displayName = namePtr;
            sub.displayDescription = descPtr;
            sub.weight = 0xFFFF;
            hr = FwpmSubLayerAdd0(engine, ref sub, IntPtr.Zero);
            if (hr != 0 && hr != 0x80320009) // already exists is fine
            {
                AppLog.Write("WFP sublayer failed hr=0x" + hr.ToString("X8"));
                return;
            }
            ready = true;
            AppLog.Write("WFP blocker ready");
        }
        catch (Exception ex)
        {
            AppLog.Write("WFP init error " + ex.Message);
        }
    }

    private static uint IpToU32(IPAddress ip)
    {
        byte[] a = ip.GetAddressBytes();
        return ((uint)a[0] << 24) | ((uint)a[1] << 16) | ((uint)a[2] << 8) | a[3];
    }

    private uint AddFilter(Guid condKey, uint ipVal, out ulong id)
    {
        FwpmFilterCondition0 cond = new FwpmFilterCondition0();
        cond.fieldKey = condKey;
        cond.matchType = 0; // FWP_MATCH_EQUAL
        cond.conditionValue.type = 3; // FWP_UINT32
        cond.conditionValue.value = new IntPtr(unchecked((int)ipVal));
        IntPtr condBuf = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(FwpmFilterCondition0)));
        try
        {
            Marshal.StructureToPtr(cond, condBuf, false);
            FwpmFilter0 f = new FwpmFilter0();
            f.filterKey = Guid.NewGuid();
            f.displayName = namePtr;
            f.displayDescription = descPtr;
            f.layerKey = LayerIpForwardV4;
            f.subLayerKey = SubLayerKey;
            f.weight.type = 0; // FWP_EMPTY = auto weight
            f.numFilterConditions = 1;
            f.filterConditions = condBuf;
            f.action.type = 0x1001; // FWP_ACTION_BLOCK
            f.action.filterType = BlockFilterType;
            return FwpmFilterAdd0(engine, ref f, IntPtr.Zero, out id);
        }
        finally
        {
            Marshal.FreeHGlobal(condBuf);
        }
    }

    public bool Ready { get { return ready; } }

    public void Block(string ip)
    {
        IPAddress addr;
        if (string.IsNullOrEmpty(ip) || !IPAddress.TryParse(ip, out addr) || addr.AddressFamily != AddressFamily.InterNetwork) return;
        lock (sync)
        {
            if (!ready || engine == IntPtr.Zero || filters.ContainsKey(ip)) return;
            uint val = IpToU32(addr);
            List<ulong> ids = new List<ulong>();
            ulong id;
            uint hrSrc = AddFilter(CondIpSourceAddress, val, out id);
            if (hrSrc == 0) ids.Add(id);
            uint hrDst = AddFilter(CondIpDestinationAddress, val, out id);
            if (hrDst == 0) ids.Add(id);
            if (ids.Count > 0)
            {
                filters[ip] = ids;
                AppLog.Write("WFP block " + ip + " filters=" + ids.Count + " hr=0x" + hrSrc.ToString("X8") + "/0x" + hrDst.ToString("X8"));
            }
            else
            {
                AppLog.Write("WFP block failed " + ip + " hr=0x" + hrSrc.ToString("X8") + "/0x" + hrDst.ToString("X8"));
            }
        }
    }

    public void Unblock(string ip)
    {
        if (string.IsNullOrEmpty(ip)) return;
        lock (sync)
        {
            List<ulong> ids;
            if (!filters.TryGetValue(ip, out ids)) return;
            foreach (ulong id in ids)
            {
                try { FwpmFilterDeleteById0(engine, id); } catch { }
            }
            filters.Remove(ip);
            AppLog.Write("WFP unblock " + ip);
        }
    }

    public void Clear()
    {
        lock (sync)
        {
            foreach (KeyValuePair<string, List<ulong>> kv in filters)
            {
                foreach (ulong id in kv.Value)
                {
                    try { FwpmFilterDeleteById0(engine, id); } catch { }
                }
            }
            filters.Clear();
        }
    }
}

class IniFile
{
    private readonly string path;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetPrivateProfileString(string section, string key, string def, StringBuilder retVal, int size, string filePath);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern long WritePrivateProfileString(string section, string key, string val, string filePath);

    public IniFile(string path) { this.path = path; }

    public string Get(string key, string def)
    {
        StringBuilder sb = new StringBuilder(2048);
        GetPrivateProfileString("settings", key, def, sb, sb.Capacity, path);
        return sb.ToString();
    }

    public void Set(string key, string val)
    {
        WritePrivateProfileString("settings", key, val == null ? "" : val, path);
    }
}

static class AppLog
{
    public static void RotateIfNeeded(string path)
    {
        try
        {
            FileInfo fi = new FileInfo(path);
            if (fi.Exists && fi.Length > 1024 * 1024)
            {
                File.Copy(path, path + ".old", true);
                File.WriteAllText(path, "");
            }
        }
        catch { }
    }

    public static void Write(string s)
    {
        try
        {
            string path = Path.Combine(Application.StartupPath, "start.log");
            RotateIfNeeded(path);
            File.AppendAllText(path,
                DateTime.Now.ToString("HH:mm:ss.fff ") + s + "\r\n");
        }
        catch { }
    }
}

class DeviceInfo
{
    public string Mac;
    public string Ip;
    public string Name;
    public string Status;
    public int Rssi;
    public double Up;
    public double Down;
}

class ConfirmDialog : Form
{
    private int secondsLeft;
    private Label lblCount;
    private System.Windows.Forms.Timer timer;

    public ConfirmDialog(string name, string ip, string mac, int seconds)
    {
        secondsLeft = seconds;
        Text = "主人确认连接";
        Font = new Font("Microsoft YaHei UI", 9.5F);
        ClientSize = new Size(440, 235);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;

        Label lblMsg = new Label();
        lblMsg.Text = "新设备请求连接：\n\n" + name + "\nIP：" + (string.IsNullOrEmpty(ip) ? "未分配（允许后自动获取）" : ip) + "\nMAC：" + mac + "\n\n允许它上网吗？";
        lblMsg.SetBounds(20, 14, 400, 116);
        Controls.Add(lblMsg);

        lblCount = new Label();
        lblCount.SetBounds(20, 134, 400, 28);
        lblCount.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
        lblCount.ForeColor = Color.Firebrick;
        lblCount.TextAlign = ContentAlignment.MiddleCenter;
        lblCount.Text = secondsLeft + " 秒内未确认将自动禁止";
        Controls.Add(lblCount);

        Button btnAllow = new Button();
        btnAllow.Text = "允许";
        btnAllow.SetBounds(100, 176, 100, 36);
        btnAllow.DialogResult = DialogResult.Yes;
        Controls.Add(btnAllow);

        Button btnDeny = new Button();
        btnDeny.Text = "禁止";
        btnDeny.SetBounds(240, 176, 100, 36);
        btnDeny.DialogResult = DialogResult.No;
        Controls.Add(btnDeny);
        CancelButton = btnDeny;

        DialogResult = DialogResult.No;
        timer = new System.Windows.Forms.Timer();
        timer.Interval = 1000;
        timer.Tick += new EventHandler(timer_Tick);
        Shown += new EventHandler(delegate(object s, EventArgs e) { timer.Start(); });
        FormClosed += new FormClosedEventHandler(delegate(object s, FormClosedEventArgs e) { timer.Stop(); timer.Dispose(); });
    }

    private void timer_Tick(object sender, EventArgs e)
    {
        secondsLeft--;
        if (secondsLeft <= 0)
        {
            timer.Stop();
            DialogResult = DialogResult.No;
            Close();
            return;
        }
        lblCount.Text = secondsLeft + " 秒内未确认将自动禁止";
    }
}

class MainForm : Form
{
    private readonly ApController ap = new ApController();
    private IcsManager ics;
    private DhcpServer dhcp;
    private List<IcsConnection> connections = new List<IcsConnection>();
    private IcsConnection apConn;
    private IcsConnection upConn;
    private bool running;
    private bool busy;
    private volatile bool confirmRequired;
    private bool loadingSettings;
    private volatile bool starting;
    private bool exiting;
    private IniFile ini;
    private readonly object icsLock = new object();
    private readonly object helperProcLock = new object();
    private Process helperProc;
    private int icsGeneration;
    private ClientBlocker blocker;
    private bool icsKept;
    private readonly object blockSync = new object();
    private readonly Dictionary<string, string> blockedIpByMac = new Dictionary<string, string>();
    private readonly Dictionary<string, int> blockedRefCount = new Dictionary<string, int>();

    private TextBox txtSsid;
    private TextBox txtPsk;
    private CheckBox chkShow;
    private ComboBox cmbUpstream;
    private Button btnToggle;
    private Label lblStatus;
    private Label lblInfo;
    private NotifyIcon tray;
    private ContextMenuStrip trayMenu;
    private ListView lvDevices;
    private CheckBox chkConfirm;
    private Button btnAllow;
    private Button btnDeny;
    private NetMeter meter;
    private System.Windows.Forms.Timer deviceTimer;
    private readonly Dictionary<string, DeviceInfo> devices = new Dictionary<string, DeviceInfo>();
    private readonly Dictionary<string, long[]> lastTraffic = new Dictionary<string, long[]>();
    private DateTime lastTrafficTime = DateTime.Now;
    private readonly HashSet<string> allowedMacs = new HashSet<string>();
    private readonly HashSet<string> deniedMacs = new HashSet<string>();
    private readonly HashSet<string> pendingMacs = new HashSet<string>();
    private readonly Dictionary<string, string> blockRules = new Dictionary<string, string>();

    public MainForm()
    {
        Text = "360随身WiFi 3 控制台";
        Font = new Font("Microsoft YaHei UI", 9F);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        ClientSize = new Size(620, 560);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
        catch { Icon = SystemIcons.Application; }

        Label lblSsid = new Label();
        lblSsid.Text = "SSID";
        lblSsid.SetBounds(18, 22, 60, 24);
        Controls.Add(lblSsid);

        txtSsid = new TextBox();
        txtSsid.SetBounds(88, 19, 480, 26);
        txtSsid.Text = "360WiFi-3";
        Controls.Add(txtSsid);

        Label lblPsk = new Label();
        lblPsk.Text = "密码";
        lblPsk.SetBounds(18, 60, 60, 24);
        Controls.Add(lblPsk);

        txtPsk = new TextBox();
        txtPsk.SetBounds(88, 57, 380, 26);
        txtPsk.UseSystemPasswordChar = true;
        txtPsk.Text = "12345678";
        Controls.Add(txtPsk);

        chkShow = new CheckBox();
        chkShow.Text = "显示";
        chkShow.SetBounds(480, 58, 80, 24);
        chkShow.CheckedChanged += new EventHandler(chkShow_CheckedChanged);
        Controls.Add(chkShow);

        Label lblUp = new Label();
        lblUp.Text = "上行网卡";
        lblUp.SetBounds(18, 98, 70, 24);
        Controls.Add(lblUp);

        cmbUpstream = new ComboBox();
        cmbUpstream.DropDownStyle = ComboBoxStyle.DropDownList;
        cmbUpstream.SetBounds(88, 95, 480, 26);
        Controls.Add(cmbUpstream);

        btnToggle = new Button();
        btnToggle.Text = "开启热点";
        btnToggle.SetBounds(88, 145, 150, 40);
        btnToggle.Click += new EventHandler(btnToggle_Click);
        Controls.Add(btnToggle);

        lblStatus = new Label();
        lblStatus.Text = "已关闭";
        lblStatus.SetBounds(18, 205, 430, 26);
        lblStatus.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
        lblStatus.ForeColor = Color.DimGray;
        Controls.Add(lblStatus);

        lblInfo = new Label();
        lblInfo.Text = "请插入 360 随身WiFi 3";
        lblInfo.SetBounds(18, 235, 580, 44);
        lblInfo.ForeColor = Color.Gray;
        Controls.Add(lblInfo);

        chkConfirm = new CheckBox();
        chkConfirm.Text = "新设备连接需确认";
        chkConfirm.SetBounds(260, 148, 200, 24);
        chkConfirm.CheckedChanged += new EventHandler(chkConfirm_CheckedChanged);
        Controls.Add(chkConfirm);

        Label lblDevices = new Label();
        lblDevices.Text = "已连接的手机";
        lblDevices.SetBounds(18, 278, 200, 24);
        lblDevices.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
        Controls.Add(lblDevices);

        lvDevices = new ListView();
        lvDevices.SetBounds(18, 305, 584, 190);
        lvDevices.View = View.Details;
        lvDevices.FullRowSelect = true;
        lvDevices.GridLines = true;
        lvDevices.Columns.Add("设备 (IP)", 200);
        lvDevices.Columns.Add("MAC", 125);
        lvDevices.Columns.Add("信号", 55);
        lvDevices.Columns.Add("上传", 75);
        lvDevices.Columns.Add("下载", 75);
        lvDevices.Columns.Add("状态", 55);
        Controls.Add(lvDevices);

        btnAllow = new Button();
        btnAllow.Text = "允许选中";
        btnAllow.SetBounds(18, 505, 110, 32);
        btnAllow.Click += new EventHandler(btnAllow_Click);
        Controls.Add(btnAllow);

        btnDeny = new Button();
        btnDeny.Text = "禁止选中";
        btnDeny.SetBounds(140, 505, 110, 32);
        btnDeny.Click += new EventHandler(btnDeny_Click);
        Controls.Add(btnDeny);

        trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("显示主界面", null, new EventHandler(trayShow_Click));
        trayMenu.Items.Add("开启热点", null, new EventHandler(trayStart_Click));
        trayMenu.Items.Add("关闭热点", null, new EventHandler(trayStop_Click));
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("退出", null, new EventHandler(trayExit_Click));

        tray = new NotifyIcon();
        tray.Text = "360随身WiFi 3";
        tray.Icon = Icon != null ? Icon : SystemIcons.Information;
        tray.ContextMenuStrip = trayMenu;
        tray.Visible = true;
        tray.DoubleClick += new EventHandler(trayShow_Click);

        txtSsid.TextChanged += new EventHandler(settings_Changed);
        txtPsk.TextChanged += new EventHandler(settings_Changed);
        cmbUpstream.SelectedIndexChanged += new EventHandler(settings_Changed);

        FormClosing += new FormClosingEventHandler(MainForm_FormClosing);
        Load += new EventHandler(MainForm_Load);
    }

    private void MainForm_Load(object sender, EventArgs e)
    {
        ini = new IniFile(Path.Combine(Application.StartupPath, "settings.ini"));
        loadingSettings = true;
        txtSsid.Text = ini.Get("ssid", "360WiFi-3");
        txtPsk.Text = ini.Get("psk", "12345678");
        chkConfirm.Checked = ini.Get("confirm", "0") == "1";
        confirmRequired = chkConfirm.Checked;
        LoadMacSet("allowed", allowedMacs);
        LoadMacSet("denied", deniedMacs);
        deviceTimer = new System.Windows.Forms.Timer();
        deviceTimer.Interval = 1000;
        deviceTimer.Tick += new EventHandler(deviceTimer_Tick);
        ReloadConnections();
        loadingSettings = false;
        try { NativeAp.SendMessage(txtPsk.Handle, 0x1501, (IntPtr)1, "留空=无密码"); } catch { }
        try { blocker = new ClientBlocker(); } catch { blocker = null; }
        Thread fw = new Thread(delegate() { EnsureFirewallRules(); });
        fw.IsBackground = true;
        fw.Start();
    }

    private void EnsureFirewallRules()
    {
        RunNetsh("advfirewall firewall delete rule name=\"360WiFi3Shell_DHCP\"");
        RunNetsh("advfirewall firewall add rule name=\"360WiFi3Shell_DHCP\" dir=in action=allow protocol=UDP localport=67 profile=any");
        RunNetsh("advfirewall firewall delete rule name=\"360WiFi3Shell_DNS\"");
        RunNetsh("advfirewall firewall add rule name=\"360WiFi3Shell_DNS\" dir=in action=allow protocol=UDP localport=53 profile=any");
        // Windows ICS runs its own DHCP allocator inside svchost on 192.168.137.1:67;
        // silence it so only our DHCP server (which enforces owner confirmation) can hand out leases.
        string svchost = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "svchost.exe");
        RunNetsh("advfirewall firewall delete rule name=\"360WiFi3Shell_BlockIcsDHCP_In\"");
        RunNetsh("advfirewall firewall add rule name=\"360WiFi3Shell_BlockIcsDHCP_In\" dir=in action=block program=\"" + svchost + "\" protocol=UDP localport=67 profile=any");
        RunNetsh("advfirewall firewall delete rule name=\"360WiFi3Shell_BlockIcsDHCP_Out\"");
        RunNetsh("advfirewall firewall add rule name=\"360WiFi3Shell_BlockIcsDHCP_Out\" dir=out action=block program=\"" + svchost + "\" protocol=UDP localport=67 profile=any");
    }

    private void ReloadConnections()
    {
        try
        {
            IcsManager.EnsureService("NlaSvc");
            IcsManager.EnsureService("SharedAccess");
            ics = new IcsManager();
            connections = ics.List();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "读取网络连接失败：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        apConn = FindApConnection(connections);
        cmbUpstream.Items.Clear();
        foreach (IcsConnection c in connections)
        {
            if (c == apConn) continue;
            if (IsVirtual(c)) continue;
            cmbUpstream.Items.Add(c);
        }

        string savedUp = ini.Get("upstream", "");
        int selected = -1;
        for (int i = 0; i < cmbUpstream.Items.Count; i++)
        {
            IcsConnection c = (IcsConnection)cmbUpstream.Items[i];
            if (c.Name == savedUp) { selected = i; break; }
        }
        if (selected < 0)
        {
            IcsConnection def = FindDefaultUpstream(connections, apConn);
            if (def != null)
            {
                for (int i = 0; i < cmbUpstream.Items.Count; i++)
                {
                    if ((IcsConnection)cmbUpstream.Items[i] == def) { selected = i; break; }
                }
            }
        }
        if (selected >= 0) cmbUpstream.SelectedIndex = selected;

        if (apConn == null) lblInfo.Text = "未找到 802.11n USB Wireless LAN Card（360随身WiFi 3）";
        else lblInfo.Text = "热点网卡：" + apConn.Name;
    }

    private static IcsConnection FindApConnection(List<IcsConnection> list)
    {
        foreach (IcsConnection c in list)
        {
            if (!string.IsNullOrEmpty(c.DeviceName) &&
                c.DeviceName.IndexOf("802.11n USB Wireless LAN Card", StringComparison.OrdinalIgnoreCase) >= 0)
                return c;
        }
        foreach (IcsConnection c in list)
        {
            if (c.Name == "WLAN 2") return c;
        }
        return null;
    }

    private static IcsConnection FindDefaultUpstream(List<IcsConnection> list, IcsConnection ap)
    {
        foreach (IcsConnection c in list)
        {
            if (c == ap || c.Status != 2) continue;
            if (IsVirtual(c)) continue;
            if (!string.IsNullOrEmpty(c.DeviceName) &&
                c.DeviceName.IndexOf("Intel(R) Wi-Fi", StringComparison.OrdinalIgnoreCase) >= 0)
                return c;
        }
        foreach (IcsConnection c in list)
        {
            if (c == ap || c.Status != 2) continue;
            if (IsVirtual(c)) continue;
            if (!string.IsNullOrEmpty(c.DeviceName) &&
                c.DeviceName.IndexOf("Ethernet", StringComparison.OrdinalIgnoreCase) >= 0)
                return c;
        }
        foreach (IcsConnection c in list)
        {
            if (c == ap || c.Status != 2) continue;
            if (!IsVirtual(c)) return c;
        }
        return null;
    }

    private static bool IsVirtual(IcsConnection c)
    {
        string d = (c.DeviceName == null ? "" : c.DeviceName).ToLowerInvariant();
        string n = (c.Name == null ? "" : c.Name).ToLowerInvariant();
        if (d.IndexOf("virtualbox") >= 0 || d.IndexOf("hyper-v") >= 0 || d.IndexOf("tailscale") >= 0 ||
            d.IndexOf("wan miniport") >= 0 || d.IndexOf("virtual") >= 0)
            return true;
        if (n.IndexOf("tailscale") >= 0 || n.IndexOf("vethernet") >= 0) return true;
        return false;
    }

    private void chkShow_CheckedChanged(object sender, EventArgs e)
    {
        txtPsk.UseSystemPasswordChar = !chkShow.Checked;
    }

    private void btnToggle_Click(object sender, EventArgs e)
    {
        if (running) StopHotspot();
        else StartHotspot();
    }

    private void StartHotspot()
    {
        if (busy) return;
        string ssid = txtSsid.Text.Trim();
        string psk = txtPsk.Text;
        if (ssid.Length < 1 || Encoding.UTF8.GetByteCount(ssid) > 31)
        {
            MessageBox.Show(this, "SSID 长度需要 1-31 字节（UTF-8，中文按 3 字节计）", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (psk.Length > 0)
        {
            int pskBytes = Encoding.UTF8.GetByteCount(psk);
            if (pskBytes < 8 || pskBytes > 63)
            {
                MessageBox.Show(this, "密码留空表示无密码；密码需要 8-63 字节（UTF-8，中文按 3 字节计）", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }
        SaveSettings();

        CancelIcsHelper();
        ReloadConnections();
        if (apConn == null)
        {
            MessageBox.Show(this, "没有找到 360随身WiFi 3 网卡，请检查设备是否插入、驱动是否安装。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        upConn = cmbUpstream.SelectedItem as IcsConnection;
        if (upConn == null)
        {
            MessageBox.Show(this, "请选择上行网卡（连接互联网的那张）", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        IntPtr hwnd = Handle;
        string apDesc = apConn == null ? "" : apConn.DeviceName;
        starting = true;
        SetBusy(true, "启动中...");

        Thread t = new Thread(delegate() { DoStartAp(ssid, psk, hwnd, apDesc); });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
    }

    private void DoStartAp(string ssid, string psk, IntPtr hwnd, string apDesc)
    {
        AppLog.Write("DoStartAp begin");
        string error = null;
        try
        {
            if (!ap.Start(ssid, psk, 6, hwnd, apDesc)) error = "热点启动失败：" + ap.LastError;
            AppLog.Write("ap.Start done error=" + (error == null ? "" : error));
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        if (exiting)
        {
            try { ap.Stop(); } catch { }
            starting = false;
            return;
        }

        try
        {
            BeginInvoke(new Action(delegate() { OnApStarted(ssid, error); }));
        }
        catch { starting = false; }
    }

    private static IPAddress[] GetUpstreamDns(string upstreamName)
    {
        List<IPAddress> list = new List<IPAddress>();
        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.Name != upstreamName && ni.Description != upstreamName) continue;
                foreach (IPAddress d in ni.GetIPProperties().DnsAddresses)
                    if (d.AddressFamily == AddressFamily.InterNetwork && !list.Contains(d)) list.Add(d);
            }
        }
        catch { }
        IPAddress pub1 = IPAddress.Parse("223.5.5.5");
        IPAddress pub2 = IPAddress.Parse("119.29.29.29");
        if (!list.Contains(pub1)) list.Add(pub1);
        if (!list.Contains(pub2)) list.Add(pub2);
        return list.ToArray();
    }

    private static bool IcsDnsWorks()
    {
        try
        {
            byte[] q = new byte[] {
                0x12,0x34,0x01,0x00,0x00,0x01,0x00,0x00,0x00,0x00,0x00,0x00,
                3,(byte)'w',(byte)'w',(byte)'w',5,(byte)'b',(byte)'a',(byte)'i',(byte)'d',(byte)'u',3,(byte)'c',(byte)'o',(byte)'m',0,
                0x00,0x01,0x00,0x01
            };
            using (UdpClient u = new UdpClient())
            {
                u.Client.ReceiveTimeout = 2500;
                u.Send(q, q.Length, new IPEndPoint(IPAddress.Parse("192.168.137.1"), 53));
                IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                byte[] r = u.Receive(ref ep);
                return r != null && r.Length > 12;
            }
        }
        catch { return false; }
    }

    private bool IsIcsAlive(int gen)
    {
        return running && !exiting && gen == icsGeneration;
    }

    private void MarkIcsReady(int gen)
    {
        AppLog.Write("ICS watchdog ready gen=" + gen);
        try
        {
            BeginInvoke(new Action(delegate()
            {
                if (!IsIcsAlive(gen) || !running) return;
                lblStatus.Text = "已开启";
                lblStatus.ForeColor = Color.SeaGreen;
            }));
        }
        catch { }
    }

    private void StartIcsWatch(int gen)
    {
        Thread t = new Thread(delegate()
        {
            for (int i = 0; i < 6; i++)
            {
                for (int w = 0; w < 5; w++)
                {
                    Thread.Sleep(1000);
                    if (!IsIcsAlive(gen)) return;
                    if (IcsDnsWorks()) { MarkIcsReady(gen); return; }
                }
                AppLog.Write("ICS watchdog retry " + (i + 1));
                bool ok = RunIcsHelper("enable", 35000);
                if (!IsIcsAlive(gen)) return;
                if (ok) { MarkIcsReady(gen); return; }
            }
            AppLog.Write("ICS watchdog gave up");
        });
        t.IsBackground = true;
        t.Start();
    }

    private void CancelIcsHelper()
    {
        lock (helperProcLock)
        {
            try
            {
                if (helperProc != null && !helperProc.HasExited) helperProc.Kill();
            }
            catch { }
        }
    }

    private bool RunIcsHelper(string action, int timeoutMs)
    {
        return RunIcsHelper(action, null, null, timeoutMs);
    }

    private bool RunIcsHelper(string action, string upName, string apName, int timeoutMs)
    {
        lock (icsLock)
        {
            try
            {
                string exe = Path.Combine(Application.StartupPath, "IcsHelper64.exe");
                if (!File.Exists(exe))
                {
                    AppLog.Write("IcsHelper64.exe missing");
                    return false;
                }
                string up = string.IsNullOrEmpty(upName) ? (upConn == null ? ini.Get("upstream", "WLAN") : upConn.Name) : upName;
                string ap = string.IsNullOrEmpty(apName) ? (apConn == null ? "WLAN 2" : apConn.Name) : apName;
                ProcessStartInfo psi = new ProcessStartInfo(exe,
                    action + " \"" + up + "\" \"" + ap + "\"");
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                Process p = Process.Start(psi);
                if (p == null) return false;
                lock (helperProcLock) { helperProc = p; }
                int t0 = Environment.TickCount;
                while (!p.HasExited)
                {
                    if (timeoutMs > 0 && unchecked(Environment.TickCount - t0) >= timeoutMs)
                    {
                        try { p.Kill(); } catch { }
                        AppLog.Write("IcsHelper timeout");
                        return false;
                    }
                    Thread.Sleep(50);
                }
                AppLog.Write("IcsHelper " + action + " exit=" + p.ExitCode);
                return p.ExitCode == 0;
            }
            catch (Exception ex)
            {
                AppLog.Write("IcsHelper exception " + ex.Message);
                return false;
            }
            finally
            {
                lock (helperProcLock) { helperProc = null; }
            }
        }
    }

    private void OnApStarted(string ssid, string error)
    {
        AppLog.Write("OnApStarted error=" + (error == null ? "" : error));
        if (exiting)
        {
            starting = false;
            try { ap.Stop(); } catch { }
            return;
        }
        if (error != null)
        {
            starting = false;
            try { ap.Stop(); } catch { }
            running = false;
            SetBusy(false, "启动失败");
            lblStatus.ForeColor = Color.Firebrick;
            MessageBox.Show(this, error, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        int gen = ++icsGeneration;
        try
        {
            string upName = upConn.Name;
            dhcp = new DhcpServer(
                IPAddress.Parse("192.168.137.1"),
                IPAddress.Parse("192.168.137.1"),
                GetUpstreamDns(upName));
            dhcp.Authorized = IsAllowedForDhcp;
            dhcp.OnClientIp = OnDhcpClientIp;
            dhcp.Start();
            AppLog.Write("DHCP started");
        }
        catch (Exception ex)
        {
            AppLog.Write("DHCP failed " + ex.Message);
            dhcp = null;
        }

        AppLog.Write("AP ready, ICS setup begin gen=" + gen);
        Thread t = new Thread(delegate() { FinishStart(ssid, gen); });
        t.IsBackground = true;
        t.Start();
    }

    private void FinishStart(string ssid, int gen)
    {
        int t0 = Environment.TickCount;
        bool ok = RunIcsHelper("enable", 35000);
        int ms = unchecked(Environment.TickCount - t0);
        AppLog.Write("ICS enable done ok=" + ok + " ms=" + ms);
        if (exiting || gen != icsGeneration)
        {
            AppLog.Write("start stale gen=" + gen);
            starting = false;
            return;
        }
        try { BeginInvoke(new Action(delegate() { FinalizeStart(ssid, gen, ok); })); }
        catch { starting = false; }
    }

    private void FinalizeStart(string ssid, int gen, bool icsOk)
    {
        if (exiting || gen != icsGeneration) { starting = false; return; }
        starting = false;
        running = true;
        lastTraffic.Clear();
        lastTrafficTime = DateTime.Now;
        try { meter = new NetMeter(); meter.Start(); }
        catch { meter = null; }
        if (deviceTimer != null) deviceTimer.Start();
        SetBusy(false, icsOk ? "已开启" : "已开启（共享异常）");
        lblStatus.ForeColor = icsOk ? Color.SeaGreen : Color.DarkOrange;
        lblInfo.Text = string.Format("SSID：{0}    热点 IP：192.168.137.1    上行：{1}", ssid, upConn.Name);
        btnToggle.Text = "关闭热点";
        SaveSettings();
        tray.ShowBalloonTip(2000, "360随身WiFi 3", "热点已开启：" + ssid, ToolTipIcon.Info);
        AppLog.Write("AP fully ready status=" + (icsOk ? "OK" : "PARTIAL"));
        if (!icsOk) StartIcsWatch(gen);
        else icsKept = true;
    }

    private void StopHotspot()
    {
        if (busy) return;
        int t0 = Environment.TickCount;
        SetBusy(true, "正在关闭...");
        CancelIcsHelper();
        int gen = ++icsGeneration;
        ClearClientBlocks();
        if (dhcp != null) { dhcp.Stop(); dhcp = null; }
        if (meter != null) { meter.Stop(); meter = null; }
        if (deviceTimer != null) deviceTimer.Stop();
        UnblockAll();
        pendingMacs.Clear();
        AppLog.Write("Stop: aux " + unchecked(Environment.TickCount - t0));
        string upName = upConn == null ? ini.Get("upstream", "WLAN") : upConn.Name;
        string apName = apConn == null ? "WLAN 2" : apConn.Name;
        Thread t = new Thread(delegate() { FinishStop(gen, upName, apName); });
        t.IsBackground = true;
        t.Start();
    }

    private void FinishStop(int gen, string upName, string apName)
    {
        int t0 = Environment.TickCount;
        string error = null;
        try { ap.Stop(); }
        catch (Exception ex) { error = ex.Message; }
        AppLog.Write("Stop: ap.Stop " + unchecked(Environment.TickCount - t0) + " (ICS kept configured)");
        try { BeginInvoke(new Action(delegate() { FinalizeStop(gen, error); })); }
        catch { running = false; }
    }

    private void FinalizeStop(int gen, string error)
    {
        if (gen != icsGeneration) return;
        running = false;
        SetBusy(false, error == null ? "已关闭" : "关闭时出错");
        lblStatus.ForeColor = error == null ? Color.DimGray : Color.Firebrick;
        lblInfo.Text = apConn == null ? "请插入 360 随身WiFi 3" : "热点网卡：" + apConn.Name;
        btnToggle.Text = "开启热点";
        AppLog.Write("Stop: ui done");
        if (error != null)
            MessageBox.Show(this, "关闭时出错：" + error, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void StopHotspotSync()
    {
        CancelIcsHelper();
        icsGeneration++;
        ClearClientBlocks();
        if (dhcp != null) { dhcp.Stop(); dhcp = null; }
        if (meter != null) { meter.Stop(); meter = null; }
        if (deviceTimer != null) deviceTimer.Stop();
        UnblockAll();
        pendingMacs.Clear();
        RunIcsHelper("disable", 30000);
        icsKept = false;
        try
        {
            if (ics != null && upConn != null && apConn != null) ics.Disable(upConn, apConn);
        }
        catch { }
        try { ap.Stop(); } catch { }
        running = false;
    }

    private void LoadMacSet(string key, HashSet<string> set)
    {
        set.Clear();
        string s = ini == null ? "" : ini.Get(key, "");
        foreach (string part in s.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string m = part.Trim().ToUpperInvariant();
            if (m.Length == 17) set.Add(m);
        }
    }

    private void SaveMacSet(string key, HashSet<string> set)
    {
        if (ini == null) return;
        ini.Set(key, string.Join(",", new List<string>(set).ToArray()));
    }

    private void chkConfirm_CheckedChanged(object sender, EventArgs e)
    {
        confirmRequired = chkConfirm.Checked;
        if (ini != null) ini.Set("confirm", chkConfirm.Checked ? "1" : "0");
        if (!confirmRequired && pendingMacs.Count > 0)
        {
            List<string> pend = new List<string>(pendingMacs);
            pendingMacs.Clear();
            foreach (string m in pend)
            {
                ReleaseClientBlock(m);
                SetAccessFlag(m, 1);
            }
        }
    }

    private bool IsAllowedForDhcp(string mac)
    {
        lock (allowedMacs)
        {
            if (deniedMacs.Contains(mac)) return false;
            if (!confirmRequired) return true;
            return allowedMacs.Contains(mac);
        }
    }

    private void OnDhcpClientIp(string mac, string ip)
    {
        bool block;
        lock (allowedMacs)
        {
            block = deniedMacs.Contains(mac) || (confirmRequired && !allowedMacs.Contains(mac));
        }
        if (block) EnforceClientBlock(mac, ip);
    }

    private void EnforceClientBlock(string mac, string ip)
    {
        if (string.IsNullOrEmpty(mac) || string.IsNullOrEmpty(ip)) return;
        IPAddress addr;
        if (!IPAddress.TryParse(ip, out addr) || addr.AddressFamily != AddressFamily.InterNetwork) return;
        byte[] a = addr.GetAddressBytes();
        if (a[0] != 192 || a[1] != 168 || a[2] != 137) return;
        lock (blockSync)
        {
            string old;
            if (blockedIpByMac.TryGetValue(mac, out old))
            {
                if (old == ip) return;
                ReleaseClientBlockLocked(mac);
            }
            blockedIpByMac[mac] = ip;
            int n;
            blockedRefCount.TryGetValue(ip, out n);
            blockedRefCount[ip] = n + 1;
            if (n == 0 && blocker != null) blocker.Block(ip);
        }
    }

    private void ReleaseClientBlockLocked(string mac)
    {
        string ip;
        if (!blockedIpByMac.TryGetValue(mac, out ip)) return;
        blockedIpByMac.Remove(mac);
        int n;
        if (blockedRefCount.TryGetValue(ip, out n))
        {
            n--;
            if (n <= 0)
            {
                blockedRefCount.Remove(ip);
                if (blocker != null) blocker.Unblock(ip);
            }
            else blockedRefCount[ip] = n;
        }
    }

    private void ReleaseClientBlock(string mac)
    {
        lock (blockSync) { ReleaseClientBlockLocked(mac); }
    }

    private void ClearClientBlocks()
    {
        lock (blockSync)
        {
            blockedIpByMac.Clear();
            blockedRefCount.Clear();
            if (blocker != null) blocker.Clear();
        }
    }

    private static string MacText(byte[] b, int off)
    {
        return string.Format("{0:X2}-{1:X2}-{2:X2}-{3:X2}-{4:X2}-{5:X2}",
            b[off], b[off + 1], b[off + 2], b[off + 3], b[off + 4], b[off + 5]);
    }

    private static byte[] MacBytes(string mac)
    {
        string[] p = mac.Split('-');
        byte[] b = new byte[6];
        for (int i = 0; i < 6 && i < p.Length; i++) byte.TryParse(p[i], System.Globalization.NumberStyles.HexNumber, null, out b[i]);
        return b;
    }

    private static string FormatRate(double bytesPerSec)
    {
        if (bytesPerSec < 1024) return ((int)bytesPerSec) + " B/s";
        if (bytesPerSec < 1024 * 1024) return (bytesPerSec / 1024.0).ToString("0.0") + " KB/s";
        return (bytesPerSec / 1024.0 / 1024.0).ToString("0.00") + " MB/s";
    }

    private List<DeviceInfo> ReadMacTable()
    {
        List<DeviceInfo> list = new List<DeviceInfo>();
        byte[] buf = new byte[0x10000];
        IntPtr p = Marshal.AllocHGlobal(buf.Length);
        try
        {
            Array.Clear(buf, 0, buf.Length);
            int rc = NativeAp.RAAP_QueryMacTableNOT_11N(p);
            if (rc != 1) return list;
            Marshal.Copy(p, buf, 0, buf.Length);
            int num = BitConverter.ToInt32(buf, 0);
            if (num < 0 || num > 64) return list;
            for (int i = 0; i < num; i++)
            {
                int off = 4 + i * 12;
                bool zero = true;
                for (int j = 0; j < 6; j++) if (buf[off + j] != 0) { zero = false; break; }
                if (zero) continue;
                DeviceInfo d = new DeviceInfo();
                d.Mac = MacText(buf, off);
                int r = (sbyte)buf[off + 9];
                if (r == 0) r = (sbyte)buf[off + 10];
                d.Rssi = r;
                list.Add(d);
            }
        }
        catch { }
        finally { Marshal.FreeHGlobal(p); }
        return list;
    }

    private Dictionary<string, string> ReadArp()
    {
        Dictionary<string, string> map = new Dictionary<string, string>();
        int size = 0;
        try
        {
            NativeAp.GetIpNetTable(IntPtr.Zero, ref size, false);
            if (size <= 0) return map;
            IntPtr p = Marshal.AllocHGlobal(size);
            try
            {
                if (NativeAp.GetIpNetTable(p, ref size, false) != 0) return map;
                int n = Marshal.ReadInt32(p);
                for (int i = 0; i < n; i++)
                {
                    int row = (int)p + 4 + i * 24;
                    int len = Marshal.ReadInt32((IntPtr)(row + 4));
                    if (len != 6) continue;
                    byte[] mac = new byte[6];
                    for (int j = 0; j < 6; j++) mac[j] = Marshal.ReadByte((IntPtr)(row + 8 + j));
                    uint addr = (uint)Marshal.ReadInt32((IntPtr)(row + 16));
                    IPAddress ip = new IPAddress((long)addr);
                    byte[] a = ip.GetAddressBytes();
                    if (a[0] != 192 || a[1] != 168 || a[2] != 137) continue;
                    string m = MacText(mac, 0);
                    if (!map.ContainsKey(m)) map[m] = ip.ToString();
                }
            }
            finally { Marshal.FreeHGlobal(p); }
        }
        catch { }
        return map;
    }

    private void deviceTimer_Tick(object sender, EventArgs e)
    {
        if (!running) return;
        try { RefreshDevices(); } catch { }
    }

    private void RefreshDevices()
    {
        List<DeviceInfo> list = ReadMacTable();
        Dictionary<string, string> arp = ReadArp();
        Dictionary<string, long[]> traffic = (meter != null && meter.Available) ? meter.Snapshot() : new Dictionary<string, long[]>();
        DateTime now = DateTime.Now;
        double sec = Math.Max(0.2, (now - lastTrafficTime).TotalSeconds);

        foreach (DeviceInfo d in list)
        {
            string ip;
            if (arp.TryGetValue(d.Mac, out ip)) d.Ip = ip;
            if ((pendingMacs.Contains(d.Mac) || deniedMacs.Contains(d.Mac)) && !string.IsNullOrEmpty(d.Ip))
                EnforceClientBlock(d.Mac, d.Ip);
            long[] cur;
            if (d.Ip != null && traffic.TryGetValue(d.Ip, out cur))
            {
                long[] prev;
                if (lastTraffic.TryGetValue(d.Ip, out prev))
                {
                    d.Up = Math.Max(0, cur[0] - prev[0]) / sec;
                    d.Down = Math.Max(0, cur[1] - prev[1]) / sec;
                }
            }
            d.Name = string.IsNullOrEmpty(d.Ip) ? "手机 " + d.Mac.Substring(15) : "手机 " + d.Ip.Substring(d.Ip.LastIndexOf('.') + 1);
            if (allowedMacs.Contains(d.Mac)) d.Status = "已允许";
            else if (deniedMacs.Contains(d.Mac)) d.Status = "已禁止";
            else if (chkConfirm.Checked) d.Status = "待确认";
            else d.Status = "已允许";
            devices[d.Mac] = d;
        }

        lastTraffic.Clear();
        foreach (KeyValuePair<string, long[]> kv in traffic) lastTraffic[kv.Key] = kv.Value;
        lastTrafficTime = now;

        UpdateDeviceList(list);
        if (chkConfirm.Checked) CheckNewDevices(list);
    }

    private void UpdateDeviceList(List<DeviceInfo> list)
    {
        string sel = null;
        if (lvDevices.SelectedItems.Count > 0) sel = (string)lvDevices.SelectedItems[0].Tag;
        lvDevices.BeginUpdate();
        lvDevices.Items.Clear();
        foreach (DeviceInfo d in list)
        {
            ListViewItem it = new ListViewItem(d.Name + "  (" + (string.IsNullOrEmpty(d.Ip) ? "-" : d.Ip) + ")");
            it.SubItems.Add(d.Mac);
            it.SubItems.Add(d.Rssi == 0 || d.Rssi <= -100 ? "-" : d.Rssi + " dBm");
            it.SubItems.Add(FormatRate(d.Up));
            it.SubItems.Add(FormatRate(d.Down));
            it.SubItems.Add(d.Status);
            it.Tag = d.Mac;
            lvDevices.Items.Add(it);
            if (sel == d.Mac) it.Selected = true;
        }
        lvDevices.EndUpdate();
    }

    private void CheckNewDevices(List<DeviceInfo> list)
    {
        foreach (DeviceInfo d in list)
        {
            if (allowedMacs.Contains(d.Mac) || deniedMacs.Contains(d.Mac)) continue;
            if (pendingMacs.Contains(d.Mac)) continue;
            pendingMacs.Add(d.Mac);
            d.Status = "待确认";
            // Block at the driver level first, then keep DHCP from leasing an address
            // (DhcpServer.Authorized rejects unconfirmed MACs) and keep the IP rule as fallback.
            SetAccessFlag(d.Mac, 0);
            if (d.Ip != null)
            {
                BlockDevice(d.Mac, d.Ip);
                EnforceClientBlock(d.Mac, d.Ip);
            }
            string mac = d.Mac;
            string ip = d.Ip;
            string name = d.Name;
            BeginInvoke(new Action(delegate()
            {
                if (!running || exiting) return;
                DialogResult r;
                using (ConfirmDialog dlg = new ConfirmDialog(name, ip, mac, 15))
                {
                    r = dlg.ShowDialog(this);
                }
                if (exiting) return;
                if (r == DialogResult.Yes) AllowDevice(mac, ip);
                else DenyDevice(mac, ip);
            }));
        }
    }

    private void AllowDevice(string mac, string ip)
    {
        pendingMacs.Remove(mac);
        lock (allowedMacs)
        {
            allowedMacs.Add(mac); deniedMacs.Remove(mac);
            SaveMacSet("allowed", allowedMacs); SaveMacSet("denied", deniedMacs);
        }
        ReleaseClientBlock(mac);
        UnblockDevice(mac);
        SetAccessFlag(mac, 1);
        AppLog.Write("device allowed " + mac);
        string m = mac;
        BeginInvoke(new Action(delegate() { RefreshDevices(); }));
    }

    private void DenyDevice(string mac, string ip)
    {
        pendingMacs.Remove(mac);
        lock (allowedMacs)
        {
            deniedMacs.Add(mac); allowedMacs.Remove(mac);
            SaveMacSet("allowed", allowedMacs); SaveMacSet("denied", deniedMacs);
        }
        BlockDevice(mac, ip);
        EnforceClientBlock(mac, ip);
        SetAccessFlag(mac, 0);
        AppLog.Write("device denied " + mac);
        string m = mac;
        BeginInvoke(new Action(delegate() { RefreshDevices(); }));
    }

    private void SetAccessFlag(string mac, int flag)
    {
        try { NativeAp.MTK_AP_WriteStaAccessInternetFlag(MacBytes(mac), flag); } catch { }
    }

    private void RunNetsh(string args)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("netsh.exe", args);
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            Process p = Process.Start(psi);
            if (p == null) { AppLog.Write("netsh start failed: " + args); return; }
            if (!p.WaitForExit(3000))
            {
                try { p.Kill(); } catch { }
                AppLog.Write("netsh timeout: " + args);
            }
        }
        catch (Exception ex) { AppLog.Write("netsh error: " + ex.Message + " :: " + args); }
    }

    private void BlockDevice(string mac, string ip)
    {
        if (string.IsNullOrEmpty(ip)) return;
        string rule = "360WiFiBlock_" + mac.Replace("-", "");
        blockRules[mac] = rule;
        RunNetsh("advfirewall firewall delete rule name=\"" + rule + "\"");
        RunNetsh("advfirewall firewall add rule name=\"" + rule + "\" dir=in action=block remoteip=" + ip + " profile=any");
        RunNetsh("advfirewall firewall add rule name=\"" + rule + "\" dir=out action=block remoteip=" + ip + " profile=any");
    }

    private void UnblockDevice(string mac)
    {
        string rule;
        if (blockRules.TryGetValue(mac, out rule))
        {
            RunNetsh("advfirewall firewall delete rule name=\"" + rule + "\"");
            blockRules.Remove(mac);
        }
    }

    private void UnblockAll()
    {
        foreach (string mac in new List<string>(blockRules.Keys)) UnblockDevice(mac);
    }

    private void btnAllow_Click(object sender, EventArgs e)
    {
        if (lvDevices.SelectedItems.Count == 0) return;
        string mac = (string)lvDevices.SelectedItems[0].Tag;
        DeviceInfo d;
        string ip = devices.TryGetValue(mac, out d) ? d.Ip : null;
        AllowDevice(mac, ip);
    }

    private void btnDeny_Click(object sender, EventArgs e)
    {
        if (lvDevices.SelectedItems.Count == 0) return;
        string mac = (string)lvDevices.SelectedItems[0].Tag;
        DeviceInfo d;
        string ip = devices.TryGetValue(mac, out d) ? d.Ip : null;
        DenyDevice(mac, ip);
    }

    private void SetBusy(bool value, string status)
    {
        busy = value;
        txtSsid.Enabled = !value;
        txtPsk.Enabled = !value;
        chkShow.Enabled = !value;
        cmbUpstream.Enabled = !value;
        btnToggle.Enabled = !value;
        lblStatus.Text = status;
    }

    private void settings_Changed(object sender, EventArgs e)
    {
        SaveSettings();
    }

    private void SaveSettings()
    {
        if (ini == null || loadingSettings) return;
        ini.Set("ssid", txtSsid.Text.Trim());
        ini.Set("psk", txtPsk.Text);
        IcsConnection sel = cmbUpstream.SelectedItem as IcsConnection;
        string up = sel != null ? sel.Name : (upConn != null ? upConn.Name : null);
        if (!string.IsNullOrEmpty(up)) ini.Set("upstream", up);
    }

    private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
    {
        SaveSettings();
        if (!exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            tray.ShowBalloonTip(1500, "360随身WiFi 3", "已最小化到托盘，热点保持运行", ToolTipIcon.Info);
            return;
        }
        if (starting)
        {
            int t0 = Environment.TickCount;
            while (starting && unchecked(Environment.TickCount - t0) < 20000)
            {
                Application.DoEvents();
                Thread.Sleep(50);
            }
        }
        if (running || icsKept) StopHotspotSync();
        if (tray != null) tray.Visible = false;
    }

    private void trayShow_Click(object sender, EventArgs e)
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void trayStart_Click(object sender, EventArgs e)
    {
        if (!running) StartHotspot();
    }

    private void trayStop_Click(object sender, EventArgs e)
    {
        if (running) StopHotspot();
    }

    private void trayExit_Click(object sender, EventArgs e)
    {
        exiting = true;
        Close();
    }
}

static class Program
{
    [STAThread]
    static void Main()
    {
        try
        {
            WindowsPrincipal principal = new WindowsPrincipal(WindowsIdentity.GetCurrent());
            if (!principal.IsInRole(WindowsBuiltInRole.Administrator))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = Application.ExecutablePath,
                        UseShellExecute = true,
                        Verb = "runas"
                    });
                }
                catch { }
                return;
            }
        }
        catch { }

        bool createdNew;
        using (Mutex mutex = new Mutex(true, "Local\\360WiFi3Shell_SingleInstance", out createdNew))
        {
            if (!createdNew)
            {
                MessageBox.Show("360随身WiFi 3 控制台已经在运行，请查看托盘图标。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Directory.SetCurrentDirectory(Application.StartupPath);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}

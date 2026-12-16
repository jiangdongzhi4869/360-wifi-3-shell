using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.ServiceProcess;
using System.Text;
using System.Threading;

class IcsHelper64
{
    class Conn
    {
        public string Name;
        public object Obj;
    }

    static dynamic sm;
    static string logPath;
    static int dnsSeq = 0x1200;

    static void Log(string s)
    {
        try
        {
            FileInfo fi = new FileInfo(logPath);
            if (fi.Exists && fi.Length > 1024 * 1024)
            {
                File.Copy(logPath, logPath + ".old", true);
                File.WriteAllText(logPath, "");
            }
            File.AppendAllText(logPath, DateTime.Now.ToString("HH:mm:ss.fff ") + s + "\r\n", Encoding.UTF8);
        }
        catch { }
    }

    static void EnsureService(string name)
    {
        try
        {
            using (ServiceController sc = new ServiceController(name))
            {
                if (sc.Status != ServiceControllerStatus.Running)
                {
                    try { sc.Start(); } catch { }
                    try { sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(6)); } catch { }
                }
            }
        }
        catch { }
    }

    static List<Conn> List()
    {
        List<Conn> list = new List<Conn>();
        try
        {
            foreach (dynamic c in sm.EnumEveryConnection)
            {
                try
                {
                    dynamic p = sm.NetConnectionProps(c);
                    Conn x = new Conn();
                    x.Name = (string)p.Name;
                    x.Obj = (object)c;
                    list.Add(x);
                }
                catch { }
            }
        }
        catch { }
        return list;
    }

    static Conn Find(List<Conn> list, string name)
    {
        foreach (Conn c in list) if (c.Name == name) return c;
        return null;
    }

    static List<IPAddress> GetIPv4(string name)
    {
        List<IPAddress> list = new List<IPAddress>();
        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.Name != name) continue;
                foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork) list.Add(ua.Address);
                }
            }
        }
        catch { }
        return list;
    }

    static bool HasGatewayIp(string apName)
    {
        foreach (IPAddress a in GetIPv4(apName))
            if (a.ToString() == "192.168.137.1") return true;
        return false;
    }

    static bool OnlyGatewayIp(string apName)
    {
        List<IPAddress> list = GetIPv4(apName);
        return list.Count == 1 && list[0].ToString() == "192.168.137.1";
    }

    static bool WaitForGatewayIp(string apName, int timeoutMs)
    {
        int t0 = Environment.TickCount;
        while (true)
        {
            if (HasGatewayIp(apName)) return true;
            if (unchecked(Environment.TickCount - t0) >= timeoutMs) return false;
            Thread.Sleep(100);
        }
    }

    static void SetStaticIp(string apName)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("netsh.exe",
                "interface ipv4 set address name=\"" + apName + "\" source=static addr=192.168.137.1 mask=255.255.255.0");
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            Process p = Process.Start(psi);
            if (p != null) p.WaitForExit(5000);
            Log("static ip set on " + apName);
        }
        catch (Exception ex) { Log("static ip error " + ex.Message); }
    }

    static bool DnsWorks(int timeoutMs)
    {
        try
        {
            int id = Interlocked.Increment(ref dnsSeq) & 0xFFFF;
            byte[] q = new byte[] {
                (byte)(id >> 8),(byte)id,0x01,0x00,0x00,0x01,0x00,0x00,0x00,0x00,0x00,0x00,
                3,(byte)'w',(byte)'w',(byte)'w',5,(byte)'b',(byte)'a',(byte)'i',(byte)'d',(byte)'u',3,(byte)'c',(byte)'o',(byte)'m',0,
                0x00,0x01,0x00,0x01
            };
            using (UdpClient u = new UdpClient())
            {
                u.Client.ReceiveTimeout = timeoutMs;
                u.Send(q, q.Length, new IPEndPoint(IPAddress.Parse("192.168.137.1"), 53));
                IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                byte[] r = u.Receive(ref ep);
                return r != null && r.Length > 12;
            }
        }
        catch { return false; }
    }

    static bool DnsReady(int timeoutMs)
    {
        int t0 = Environment.TickCount;
        while (true)
        {
            int left = timeoutMs - unchecked(Environment.TickCount - t0);
            if (left <= 0) return false;
            int wait = left < 800 ? left : 800;
            if (DnsWorks(wait)) return true;
            Thread.Sleep(150);
        }
    }

    static bool EnsureConfigured(string upName, string apName)
    {
        EnsureService("NlaSvc");
        EnsureService("SharedAccess");
        EnsureService("ipnat");
        List<Conn> list = List();
        Conn up = Find(list, upName);
        Conn ap = Find(list, apName);
        if (up == null || ap == null) { Log("conn missing up=" + upName + " ap=" + apName); return false; }
        dynamic pc = sm.INetSharingConfigurationForINetConnection(up.Obj);
        dynamic qc = sm.INetSharingConfigurationForINetConnection(ap.Obj);
        bool bothOn = false;
        try { bothOn = (bool)pc.SharingEnabled && (bool)qc.SharingEnabled; } catch { }
        if (bothOn)
        {
            Log("sharing already enabled");
        }
        else
        {
            bool was = false;
            foreach (Conn c in list)
            {
                try
                {
                    dynamic cfg = sm.INetSharingConfigurationForINetConnection(c.Obj);
                    if ((bool)cfg.SharingEnabled)
                    {
                        int t0 = Environment.TickCount;
                        cfg.DisableSharing();
                        was = true;
                        Log("disable " + c.Name + " ms=" + unchecked(Environment.TickCount - t0));
                    }
                }
                catch { }
            }
            Log("enable was=" + was);
            if (was) Thread.Sleep(300);
            pc.EnableSharing(0);
            qc.EnableSharing(1);
            EnsureService("ipnat");
        }
        if (!WaitForGatewayIp(apName, 3000) || !OnlyGatewayIp(apName))
        {
            SetStaticIp(apName);
            WaitForGatewayIp(apName, 1500);
        }
        return true;
    }

    static bool ServiceRunning(string name)
    {
        try
        {
            using (ServiceController sc = new ServiceController(name))
            {
                return sc.Status == ServiceControllerStatus.Running;
            }
        }
        catch { return false; }
    }

    static bool Enable(string upName, string apName)
    {
        if (!EnsureConfigured(upName, apName)) return false;
        EnsureService("ipnat");
        // Clients receive upstream/public DNS from our own DHCP, so the ICS DNS proxy
        // does not need to be ready before the hotspot is reported as open.
        bool ipOk = HasGatewayIp(apName);
        bool natOk = ServiceRunning("ipnat");
        Log("enabled ip=" + ipOk + " ipnat=" + natOk);
        if (!ipOk)
        {
            SetStaticIp(apName);
            WaitForGatewayIp(apName, 1500);
            ipOk = HasGatewayIp(apName);
        }
        return ipOk && natOk;
    }

    static void Disable(string upName, string apName)
    {
        try
        {
            List<Conn> list = List();
            Conn up = Find(list, upName);
            Conn ap = Find(list, apName);
            if (up != null)
            {
                dynamic c = sm.INetSharingConfigurationForINetConnection(up.Obj);
                if ((bool)c.SharingEnabled)
                {
                    int t0 = Environment.TickCount;
                    c.DisableSharing();
                    Log("disable public ms=" + unchecked(Environment.TickCount - t0));
                }
            }
            if (ap != null)
            {
                dynamic c = sm.INetSharingConfigurationForINetConnection(ap.Obj);
                bool en = false;
                try { en = (bool)c.SharingEnabled; } catch { }
                Log("private enabled after public=" + en);
                if (en)
                {
                    int t0 = Environment.TickCount;
                    c.DisableSharing();
                    Log("disable private ms=" + unchecked(Environment.TickCount - t0));
                }
            }
        }
        catch (Exception ex) { Log("disable error " + ex.Message); }
    }

    static int Main(string[] args)
    {
        logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ics_helper.log");
        Log("start args=" + string.Join(" ", args));
        try
        {
            Type t = Type.GetTypeFromProgID("HNetCfg.HNetShare");
            if (t == null) { Log("COM missing"); return 3; }
            sm = Activator.CreateInstance(t);
            if (args.Length < 3) { Log("usage"); return 3; }
            string action = args[0];
            string up = args[1];
            string ap = args[2];
            if (action == "disable") { Disable(up, ap); Log("disable done"); return 0; }
            bool ok = Enable(up, ap);
            Log("enable result=" + ok);
            return ok ? 0 : 2;
        }
        catch (Exception ex)
        {
            Log("exception " + ex);
            return 3;
        }
    }
}

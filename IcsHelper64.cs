using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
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

    static void Log(string s)
    {
        try
        {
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

    static void RestartServices()
    {
        try
        {
            using (ServiceController sa = new ServiceController("SharedAccess"))
            {
                if (sa.Status == ServiceControllerStatus.Running)
                {
                    sa.Stop();
                    sa.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(8));
                }
            }
        }
        catch { }
        try
        {
            using (ServiceController ip = new ServiceController("ipnat"))
            {
                if (ip.Status == ServiceControllerStatus.Running)
                {
                    ip.Stop();
                    ip.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(5));
                }
            }
        }
        catch { }
        EnsureService("SharedAccess");
        EnsureService("ipnat");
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

    static bool DnsWorks()
    {
        try
        {
            byte[] q = new byte[] {
                0x12,0x34,0x01,0x00,0x00,0x01,0x00,0x00,0x00,0x00,0x00,0x00,
                3,(byte)'w',(byte)'w',(byte)'w',7,(byte)'b',(byte)'a',(byte)'i',(byte)'d',(byte)'u',3,(byte)'c',(byte)'o',(byte)'m',0,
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

    static bool Enable(string upName, string apName)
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
        bool was = false;
        if ((bool)pc.SharingEnabled) { pc.DisableSharing(); was = true; }
        if ((bool)qc.SharingEnabled) { qc.DisableSharing(); was = true; }
        Log("enable was=" + was);
        if (was) Thread.Sleep(3000);
        pc.EnableSharing(0);
        qc.EnableSharing(1);
        EnsureService("ipnat");
        SetStaticIp(apName);
        Thread.Sleep(4000);
        bool ok = DnsWorks();
        Log("dns first=" + ok);
        if (!ok)
        {
            Log("retry restart services");
            RestartServices();
            try
            {
                Type t2 = Type.GetTypeFromProgID("HNetCfg.HNetShare");
                if (t2 != null) sm = Activator.CreateInstance(t2);
            }
            catch { }
            list = List();
            up = Find(list, upName);
            ap = Find(list, apName);
            if (up == null || ap == null) return false;
            pc = sm.INetSharingConfigurationForINetConnection(up.Obj);
            qc = sm.INetSharingConfigurationForINetConnection(ap.Obj);
            if ((bool)pc.SharingEnabled) pc.DisableSharing();
            if ((bool)qc.SharingEnabled) qc.DisableSharing();
            Thread.Sleep(3000);
            pc.EnableSharing(0);
            qc.EnableSharing(1);
            EnsureService("ipnat");
            SetStaticIp(apName);
            Thread.Sleep(4000);
            ok = DnsWorks();
            Log("dns retry=" + ok);
        }
        return ok;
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
                if ((bool)c.SharingEnabled) c.DisableSharing();
            }
            if (ap != null)
            {
                dynamic c = sm.INetSharingConfigurationForINetConnection(ap.Obj);
                if ((bool)c.SharingEnabled) c.DisableSharing();
            }
        }
        catch { }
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

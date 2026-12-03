// Hardware - odczyt czujników i limit ładowania baterii. Tylko dla GigabyteLed.exe (C# 5, .NET Framework 4).
//
// Źródło: metody WMI firmware Gigabyte (root\WMI, GB_WMIACPI_Get/Set) - wymagają uprawnień administratora.
// Limit ładowania odtworzony 1:1 z GCC (ucNotebook.dll, GeneralVD.ChargeMode_Change) - GCC zna tylko 3 warianty:
//   Standard: SetChargePolicy(0), SetChargeStop(100)
//   80 %:     SetChargePolicy(4), SetChargeStop(80)
//   60 %:     SetChargePolicy(4), SetChargeStop(60)
// Temperatury dysków: Windows Storage WMI (MSFT_PhysicalDisk -> MSFT_StorageReliabilityCounter).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Management;
using System.Text;

namespace GigabyteLed
{
    public static class Hardware
    {
        // ------------------------------------------------------------ WMI Gigabyte

        static ManagementObject Instance(string cls)
        {
            var opts = new ConnectionOptions { EnablePrivileges = true, Impersonation = ImpersonationLevel.Impersonate };
            using (var mc = new ManagementClass(new ManagementScope(@"root\WMI", opts), new ManagementPath(cls), null))
                foreach (ManagementObject o in mc.GetInstances()) return o;
            throw new InvalidOperationException("brak klasy WMI " + cls);
        }

        static void Set(ManagementObject o, string method, int value)
        {
            using (ManagementBaseObject p = o.GetMethodParameters(method))
            {
                p["Data"] = (byte)value;
                o.InvokeMethod(method, p, null);
            }
        }

        static int Get(ManagementObject o, string method)
        {
            using (ManagementBaseObject r = o.InvokeMethod(method, null, null))
                return Convert.ToInt32(r["Data"], CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------ bateria

        /// Ustawia limit ładowania (100, 80 albo 60). Rzuca wyjątek np. przy braku uprawnień.
        public static void ApplyChargeLimit(int limit)
        {
            if (limit != 100 && limit != 80 && limit != 60) throw new ArgumentOutOfRangeException("limit", "dozwolone: 100, 80, 60");
            using (ManagementObject s = Instance("GB_WMIACPI_Set"))
            {
                Set(s, "SetChargePolicy", limit == 100 ? 0 : 4);
                Set(s, "SetChargeStop", limit);
            }
        }

        /// Limit obowiązujący w firmware (100 = bez limitu); -1 przy błędzie.
        public static int ReadChargeLimit()
        {
            try
            {
                using (ManagementObject g = Instance("GB_WMIACPI_Get"))
                    return Get(g, "GetChargePolicy") == 0 ? 100 : Get(g, "GetChargeStop");
            }
            catch { return -1; }
        }

        // ------------------------------------------------------------ odczyty

        static DateTime ssdTime = DateTime.MinValue;
        static List<string> ssdCache = new List<string>();

        /// Odczyty dla konfiguratora: linie "klucz=wartość" (ssd może wystąpić kilka razy: "nazwa|°C").
        /// Dyski odpytywane najwyżej co 10 s - to wolne zapytanie.
        public static string Readings()
        {
            var sb = new StringBuilder();
            using (ManagementObject g = Instance("GB_WMIACPI_Get"))
            {
                Line(sb, "cpu", Get(g, "getCpuTemp"));
                Line(sb, "gpu", Get(g, "getGpuTemp1"));
                Line(sb, "fan1", Rpm(Get(g, "getRpm1")));
                Line(sb, "fan2", Rpm(Get(g, "getRpm2")));
                Line(sb, "cycles", Get(g, "getBattCyc1"));
                Line(sb, "charge_limit", Get(g, "GetChargePolicy") == 0 ? 100 : Get(g, "GetChargeStop"));
            }
            if (DateTime.UtcNow - ssdTime > TimeSpan.FromSeconds(10))
            {
                ssdCache = ReadSsd();
                ssdTime = DateTime.UtcNow;
            }
            foreach (string s in ssdCache) sb.Append("ssd=").Append(s).Append('\n');
            return sb.ToString();
        }

        static void Line(StringBuilder sb, string key, int value) { sb.Append(key).Append('=').Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n'); }

        // firmware zwraca obroty z zamienioną kolejnością bajtów (np. 0xAC08 -> 0x08AC = 2220)
        static int Rpm(int v) { return ((v & 0xFF) << 8) | ((v >> 8) & 0xFF); }

        static List<string> ReadSsd()
        {
            var list = new List<string>();
            try
            {
                var scope = new ManagementScope(@"root\Microsoft\Windows\Storage");
                using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSFT_PhysicalDisk") /* GetRelated potrzebuje klucza (ObjectId) */))
                    foreach (ManagementObject d in searcher.Get())
                        using (d)
                            foreach (ManagementObject r in d.GetRelated("MSFT_StorageReliabilityCounter"))
                                using (r)
                                {
                                    object t = r["Temperature"];
                                    if (t != null && Convert.ToInt32(t, CultureInfo.InvariantCulture) > 0)
                                        list.Add(Convert.ToString(d["FriendlyName"], CultureInfo.InvariantCulture).Replace('|', ' ').Trim() + "|" + Convert.ToInt32(t, CultureInfo.InvariantCulture));
                                }
            }
            catch { }
            return list;
        }

        public static bool IsAccessDenied(Exception ex)
        {
            var me = ex as ManagementException;
            return ex is UnauthorizedAccessException || (me != null && me.ErrorCode == ManagementStatus.AccessDenied);
        }
    }
}

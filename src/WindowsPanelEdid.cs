using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;

internal static class WindowsPanelEdid
{
    internal static byte[] Read(DisplayTopology.Target target)
    {
        string[] parts = target.MonitorPath.Split('#');
        Guid interfaceClass;
        if (parts.Length != 4 || !parts[0].Equals(@"\\?\DISPLAY", StringComparison.OrdinalIgnoreCase) ||
            parts[1].Length == 0 || parts[2].Length == 0 || !Guid.TryParse(parts[3], out interfaceClass))
            throw new InvalidDataException("Windows monitor device path cannot be bound to an EDID instance.");
        string instance = @"DISPLAY\" + parts[1] + @"\" + parts[2];
        try
        {
            const string scope = @"root\wmi";
            var matches = new List<ManagementPath>();
            using (var search = new ManagementObjectSearcher(scope, "SELECT * FROM WmiMonitorDescriptorMethods"))
            using (ManagementObjectCollection instances = search.Get())
                foreach (ManagementObject item in instances)
                    using (item)
                        if (item["Active"] is bool && (bool)item["Active"] &&
                            MatchesInstance(instance, item["InstanceName"] as string))
                            matches.Add(item.Path);
            if (matches.Count != 1)
                throw new IOException("Expected exactly one active Windows EDID instance for " + instance + ".");

            using (var monitor = new ManagementObject(new ManagementScope(scope), matches[0], null))
            {
                OledRead.Log("Reading active Windows EDID instance {0}", monitor["InstanceName"]);
                byte[] first = ReadBlock(monitor, 0);
                if (first[126] > 1) throw new InvalidDataException("Windows EDID exceeds the known two-block format.");
                return first[126] == 0 ? first : first.Concat(ReadBlock(monitor, 1)).ToArray();
            }
        }
        catch (ManagementException error)
        {
            throw new IOException("Windows EDID query failed: " + error.Message, error);
        }
        catch (COMException error)
        {
            throw new IOException("Windows EDID provider failed: " + error.Message, error);
        }
    }

    internal static bool MatchesInstance(string device, string instance)
    {
        if (instance == null) return false;
        if (device.Equals(instance, StringComparison.OrdinalIgnoreCase)) return true;
        string prefix = device + "_";
        return instance.Length > prefix.Length && instance.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            instance.Skip(prefix.Length).All(c => c >= '0' && c <= '9');
    }

    private static byte[] ReadBlock(ManagementObject monitor, byte index)
    {
        const string method = "WmiGetMonitorRawEEdidV1Block";
        using (ManagementBaseObject input = monitor.GetMethodParameters(method))
        {
            input["BlockId"] = index;
            using (ManagementBaseObject response = monitor.InvokeMethod(method, input, null))
            {
                if (response == null) throw new IOException("Missing EDID response.");
                var fields = response.Properties.Cast<PropertyData>().ToDictionary(
                    p => p.Name, p => p.Value, StringComparer.OrdinalIgnoreCase);
                OledRead.Log("EDID block {0} fields: {1}", index, string.Join(", ", fields.Keys));
                return ParseBlock(fields, index);
            }
        }
    }

    internal static byte[] ParseBlock(IDictionary<string, object> fields, byte index)
    {
        object status, content;
        if (fields.TryGetValue("ReturnValue", out status) && (!(status is uint) || (uint)status != 0))
            throw new IOException("Windows rejected EDID block " + index + ", status " + status);
        if (!fields.TryGetValue("BlockContent", out content) || !(content is byte[]) || ((byte[])content).Length != 128)
            throw new IOException("Missing or invalid EDID block " + index + ". Fields: " + string.Join(", ", fields.Keys));
        return (byte[])content;
    }
}

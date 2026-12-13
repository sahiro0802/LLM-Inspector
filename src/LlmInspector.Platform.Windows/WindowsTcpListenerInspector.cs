using System.Diagnostics;
using System.Net;

namespace LlmInspector.Platform.Windows;

public static class WindowsTcpListenerInspector
{
    public static IReadOnlyList<string> FindOllamaListeningUrls()
    {
        var urls = new List<string>();
        try
        {
            var ollamaPids = new HashSet<int>();
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    if (p.ProcessName.Contains("ollama", StringComparison.OrdinalIgnoreCase))
                    {
                        ollamaPids.Add(p.Id);
                    }
                }
                catch
                {
                }
                finally
                {
                    p.Dispose();
                }
            }

            if (ollamaPids.Count == 0)
            {
                return urls;
            }

            foreach (var (address, port, pid) in NativeMethods.GetIpv4TcpListeners())
            {
                if (!ollamaPids.Contains(pid))
                {
                    continue;
                }

                // Skip ephemeral internal helper ports unless standard or only listener
                string host = address.Equals(IPAddress.Any) ? "127.0.0.1" : address.ToString();
                urls.Add($"http://{host}:{port}");
            }

            // Prefer port 11434 first
            return urls
                .OrderByDescending(u => u.EndsWith(":11434", StringComparison.Ordinal))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return urls;
        }
    }
}

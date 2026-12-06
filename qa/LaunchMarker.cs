using System;
using System.IO;
using System.Reflection;

internal static class LaunchMarker
{
    private static void Main()
    {
        var here=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        File.AppendAllText(Path.Combine(here,"launch-events.txt"),DateTime.UtcNow.ToString("O")+Environment.NewLine);
    }
}

using System;
using System.IO;
using System.Xml;

namespace OpenUad.Data;

public sealed record UadInstallInfo(
    string RootDirectory,
    string DataDirectory,
    string? Revision,
    bool HasResourcesAssets,
    bool HasModsDirectory);

/// <summary>
/// Read-only discovery helper for a local Ultimate Admiral: Dreadnoughts installation.
/// </summary>
public static class UadInstallLocator
{
    public const string DefaultSteamPath = @"C:\Games\Steam\steamapps\common\Ultimate Admiral Dreadnoughts";

    public static UadInstallInfo? Inspect(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) || !Directory.Exists(rootDirectory))
        {
            return null;
        }

        string dataDir = Path.Combine(rootDirectory, "Ultimate Admiral Dreadnoughts_Data");
        bool hasResources = File.Exists(Path.Combine(dataDir, "resources.assets"));
        bool hasMods = Directory.Exists(Path.Combine(rootDirectory, "Mods"));
        string? revision = TryReadRevision(Path.Combine(rootDirectory, "version.xml"));

        return new UadInstallInfo(rootDirectory, dataDir, revision, hasResources, hasMods);
    }

    public static string? TryReadRevision(string versionXmlPath)
    {
        if (!File.Exists(versionXmlPath))
        {
            return null;
        }
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreWhitespace = true,
            };
            using var reader = XmlReader.Create(versionXmlPath, settings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element &&
                    reader.Name.Equals("revision", StringComparison.OrdinalIgnoreCase))
                {
                    string val = reader.ReadElementContentAsString().Trim();
                    return val.Length > 0 ? val : null;
                }
            }
        }
        catch (Exception)
        {
            return null;
        }
        return null;
    }
}

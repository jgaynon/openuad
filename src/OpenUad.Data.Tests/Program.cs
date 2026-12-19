using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenUad.Data;

namespace OpenUad.Data.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static int Main()
    {
        Run("UadCsvParser parses vanilla dialect (@ prefix, comments, quotes, enabled, first-enabled-wins)", TestVanillaCsvDialect);
        Run("UadCsvParser parses TAF dialect (hullData defaults, mounts composite keys + -1)", TestTafCsvDialect);
        Run("ParamStore preserves literal-space keys and parses typed values safely", TestParamStore);
        Run("ModOverlayLoader composes baseline + replacements + sparse overrides deterministically", TestModOverlayLoader);
        Run("UadInstallLocator reads version.xml safely and rejects DTD payloads", TestInstallLocator);
        Run("UadSaveReader decodes synthetic MessagePack and real local campaign save if present", TestSaveReader);
        Run("ModOverlayLoader loads real local DIP 1.3.6 HF1 Mods/ if present (0 errors)", TestRealLocalDipIfPresent);

        Console.WriteLine($"OpenUad.Data.Tests: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            _passed++;
        }
        catch (Exception ex)
        {
            _failed++;
            Console.Error.WriteLine($"FAIL {name}: {ex.Message}");
        }
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    private static void TestVanillaCsvDialect()
    {
        string csv =
            "preamble ignored\n" +
            "@name,enabled,val,#note\n" +
            "# comment row\n" +
            "default,1,0,def\n" +
            "dup_row,0,old,disabled first\n" +
            "dup_row,1,\"hello, \"\"world\"\"\",enabled second\n" +
            "dup_row,1,third,ignored third\n" +
            "kept_row,,42,inherits enabled=1\n";

        var table = UadCsvParser.ParseVanilla("parts", Encoding.UTF8.GetBytes(csv), "parts.csv");
        Assert(table.Columns.SequenceEqual(new[] { "name", "enabled", "val" }), "Comment column must be dropped");
        Assert(table.GetCell("dup_row", "val") == "hello, \"world\"", $"Expected first-enabled-wins quoted value, got {table.GetCell("dup_row", "val")}");
        Assert(table.GetCell("kept_row", "val") == "42", "kept_row missing");
        Assert(table.Diagnostics.Any(d => d.Code == "duplicate-name"), "Third enabled duplicate must warn");
        Assert(table.Diagnostics.Any(d => d.Code == "disabled-duplicate"), "Disabled-then-enabled duplicate must emit info");
    }

    private static void TestTafCsvDialect()
    {
        string hullCsv =
            "# comment before header\n" +
            "@name,waterline,stabilityForward,sectioning\n" +
            "default,0,0.05,cyclical\n" +
            "hull_a,,0.1,\n";
        var hulls = UadCsvParser.ParseTaf("hullData", Encoding.UTF8.GetBytes(hullCsv), "hullData.csv");
        Assert(hulls.GetCell("hull_a", "waterline") == "0", "Empty cell must inherit default row");
        Assert(hulls.GetCell("hull_a", "stabilityForward") == "0.1", "Explicit cell must override default");
        Assert(hulls.GetCell("hull_a", "sectioning") == "cyclical", "Sectioning must inherit default");

        string mountsCsv =
            "@index,enabled,parent,rotation\n" +
            "default,1,,0\n" +
            "1,1,hull_a,90\n" +
            "-1,1,hull_a,180\n";
        var mounts = UadCsvParser.ParseTaf("mounts", Encoding.UTF8.GetBytes(mountsCsv), "mounts.csv");
        Assert(mounts.GetCell("hull_a/1", "rotation") == "90", "Composite key hull_a/1 expected");
        Assert(mounts.Order.Count == 2, $"Expected 2 mounts including -1 new mount, got {mounts.Order.Count}");
    }

    private static void TestParamStore()
    {
        string csv =
            "name,value\n" +
            "peace_enemy_vp_ratio ,2.5\n" +
            "tension_ vs_enemyofally,7.5\n" +
            "flag_on,true\n" +
            "flag_off,0\n" +
            "bad_comma,\"0,5\"\n" +
            "grouped_budget,\"75,000,000.\"\n" +
            "grouped_integer,\"12,345\"\n";
        var t = UadCsvParser.ParseVanilla("params", Encoding.UTF8.GetBytes(csv), "params.csv");
        var ps = ParamStore.FromTable(t);
        Assert(Math.Abs(ps.GetFloat("peace_enemy_vp_ratio ", 2.0f) - 2.5f) < 1e-5f, "Trailing-space key must match exactly");
        Assert(Math.Abs(ps.GetFloat("peace_enemy_vp_ratio", 2.0f) - 2.0f) < 1e-5f, "Trimmed key must NOT match trailing-space key");
        Assert(Math.Abs(ps.GetFloat("tension_ vs_enemyofally", 5.0f) - 7.5f) < 1e-5f, "Internal-space key must match");
        Assert(ps.GetBool("flag_on", false), "flag_on must be true");
        Assert(!ps.GetBool("flag_off", true), "flag_off must be false");
        Assert(Math.Abs(ps.GetFloat("bad_comma", 1.25f) - 1.25f) < 1e-5f, "Locale comma-decimal must safely fall back");
        Assert(ps.GetFloat("grouped_budget", -1) == 75_000_000f, "The vanilla grouped budget must parse");
        Assert(ps.GetInt("grouped_integer", -1) == 12_345, "Grouped integers must parse");
    }

    private static void TestModOverlayLoader()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "openuad-data-test-" + Guid.NewGuid().ToString("N"));
        string baseDir = Path.Combine(tmp, "base");
        string modA = Path.Combine(tmp, "modA");
        string modB = Path.Combine(tmp, "modB");
        Directory.CreateDirectory(baseDir);
        Directory.CreateDirectory(modA);
        Directory.CreateDirectory(modB);
        try
        {
            File.WriteAllText(Path.Combine(baseDir, "params.csv"), "name,value\nk1,1.0\nk2,2.0\n");
            File.WriteAllText(Path.Combine(baseDir, "parts.csv"), "name,cost,weight\nhull_a,100,50\n");
            File.WriteAllText(Path.Combine(modA, "params_override.csv"), "name,value\nk1,1.5\n");
            File.WriteAllText(Path.Combine(modA, "parts_override.csv"), "name,cost,weight\nhull_a,120,\n");
            File.WriteAllText(Path.Combine(modB, "params_override.csv"), "name,value\nk2,3.0\n");

            var loaded = ModOverlayLoader.Load(baseDir, new[]
            {
                new ModLayerSpec("modA", modA),
                new ModLayerSpec("modB", modB),
            });
            Assert(Math.Abs(loaded.Params.GetFloat("k1", 0f) - 1.5f) < 1e-5f, "modA override failed");
            Assert(Math.Abs(loaded.Params.GetFloat("k2", 0f) - 3.0f) < 1e-5f, "modB override failed");
            var parts = loaded.GetTable("parts");
            Assert(parts is not null && parts.GetCell("hull_a", "cost") == "120" && parts.GetCell("hull_a", "weight") == "50",
                "Sparse override should preserve unmodified columns");
            Assert(!loaded.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error), "No errors expected");
        }
        finally
        {
            Directory.Delete(tmp, recursive: true);
        }
    }

    private static void TestInstallLocator()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "openuad-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tmp, "Ultimate Admiral Dreadnoughts_Data"));
        try
        {
            File.WriteAllText(Path.Combine(tmp, "version.xml"), "<version><revision>12345</revision></version>");
            File.WriteAllText(Path.Combine(tmp, "Ultimate Admiral Dreadnoughts_Data", "resources.assets"), "");
            var info = UadInstallLocator.Inspect(tmp);
            Assert(info is not null && info.Revision == "12345" && info.HasResourcesAssets, "Install info mismatch");

            File.WriteAllText(Path.Combine(tmp, "version.xml"), "<!DOCTYPE foo [<!ENTITY x \"1\">]><version><revision>&x;</revision></version>");
            Assert(UadInstallLocator.TryReadRevision(Path.Combine(tmp, "version.xml")) is null, "DTD XML must be rejected");
        }
        finally
        {
            Directory.Delete(tmp, recursive: true);
        }
    }

    private static void TestSaveReader()
    {
        // Synthetic uncompressed 35-element MessagePack array (0xDC 0x00 0x23)
        using var ms = new MemoryStream();
        ms.WriteByte(0xDC); ms.WriteByte(0x00); ms.WriteByte(35);
        for (int i = 0; i < 35; i++)
        {
            switch (i)
            {
                case 1: ms.WriteByte(7); break;                // CampaignVersion = 7
                case 2: ms.WriteByte(2); break;                // DesiredState = WorldMap (2)
                case 3: ms.WriteByte(0xCD); ms.WriteByte(0x07); ms.WriteByte(0x6C); break; // StartYear = 1900
                case 4: ms.WriteByte(0xA4); ms.Write(Encoding.UTF8.GetBytes("test")); break;
                case 5: ms.WriteByte(0x91); ms.WriteByte(12); break; // CurrentDate = [12]
                case 25: ms.WriteByte(0xC2); break;            // CreateOwnFleet = false
                case 26: ms.WriteByte(0xC2); break;            // CampaignCompleted = false
                case 27: ms.WriteByte(1); break;               // Difficulty = Hard (1)
                default: ms.WriteByte(0xC0); break;            // nil
            }
        }
        var summary = UadSaveReader.ReadBytes(ms.ToArray());
        Assert(summary.Compression == "none", $"Expected none, got {summary.Compression}");
        Assert(summary.ArrayLength == 35, "Expected 35 elements");
        Assert(summary.StartYear == 1900 && summary.CurrentTurn == 12 && summary.FriendlyName == "test", "Synthetic save fields mismatch");

        // Also verify against a real local LZ4-compressed campaign save copy if present (skipped in CI)
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            string cand = Path.Combine(dir, "testdata", "iso-dip", "t0.bin");
            if (File.Exists(cand))
            {
                var realSave = UadSaveReader.ReadFile(cand);
                Assert(realSave.Compression is "lz4-block" or "lz4-block-array", $"Expected LZ4 compression, got {realSave.Compression}");
                Assert(realSave.StartYear is >= 1890 and <= 2000, $"Unexpected real save StartYear {realSave.StartYear}");
                Assert(realSave.CurrentTurn is >= 0, $"Unexpected real save CurrentTurn {realSave.CurrentTurn}");
                break;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
    }

    private static void TestRealLocalDipIfPresent()
    {
        // Locate repo root by walking up from base directory; skip cleanly in CI where testdata/ is absent.
        string? dir = AppContext.BaseDirectory;
        string? dipMods = null;
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            string cand = Path.Combine(dir, "testdata", "iso-dip", "game", "Mods");
            if (Directory.Exists(cand))
            {
                dipMods = cand;
                break;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        if (dipMods is null)
        {
            return;
        }

        var loaded = ModOverlayLoader.Load(null, new[] { new ModLayerSpec("dip", dipMods) });
        var errors = loaded.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert(errors.Count == 0, $"Expected 0 errors loading real DIP Mods/, got {errors.Count}: {string.Join("; ", errors.Take(3))}");
        Assert(loaded.Tables.Count >= 25, $"Expected >= 25 DIP tables, got {loaded.Tables.Count}");
        Assert(loaded.Params.ContainsKey("peace_enemy_vp_ratio "), "DIP params must contain literal-space peace_enemy_vp_ratio ");
        var mounts = loaded.GetTable("mounts");
        Assert(mounts is not null && mounts.Order.Count >= 35000, $"Expected >= 35,000 DIP mounts, got {mounts?.Order.Count}");
    }
}

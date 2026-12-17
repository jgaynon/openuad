using System.Globalization;
using UadCalendar;

namespace UadCalendar.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static void Test(string name, Action body)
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

    private static void AssertEqual<T>(T expected, T actual, string? note = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            string suffix = note is null ? "" : $" ({note})";
            throw new Exception($"expected {expected}, got {actual}{suffix}");
        }
    }

    private static void AssertTrue(bool cond, string message)
    {
        if (!cond)
            throw new Exception(message);
    }

    private static void AssertThrows<TException>(Action action, string message)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        catch (Exception other)
        {
            throw new Exception($"{message}: expected {typeof(TException).Name}, got {other.GetType().Name}");
        }
        throw new Exception($"{message}: expected {typeof(TException).Name}, but no exception was thrown");
    }

    // --- LanguagePack / LocalizationSession helpers (synthetic in-memory data only) ---

    private const string SemiEscape = "◙"; // ◙ decodes to ';' in values only

    private static LanguagePack Pack(params string[] lines) =>
        LanguagePack.Parse(new StringReader(string.Join("\n", lines)));

    private static void AssertSeq(IReadOnlyList<string> actual, params string[] expected)
    {
        AssertEqual(expected.Length, actual.Count, "option count");
        for (int i = 0; i < expected.Length; i++)
            AssertEqual(expected[i], actual[i], $"option[{i}]");
    }

    private static void AssertNotMutable<T>(IReadOnlyList<T> list, T sample, bool checkConcreteType)
    {
        AssertTrue(list is not List<T>, "must not expose List<T>");
        if (checkConcreteType)
            AssertTrue(list is not T[], "must not expose a settable array");
        if (list is ICollection<T> coll)
        {
            AssertTrue(coll.IsReadOnly, "ICollection<T>.IsReadOnly must be true");
            AssertThrows<NotSupportedException>(() => coll.Add(sample), "Add must throw");
        }
        if (list is IList<T> il && il.Count > 0)
            AssertThrows<NotSupportedException>(() => il[0] = sample, "indexer set must throw");
    }

    public static int Main()
    {
        // --- 1. GameDate ---

        Test("GameDate.AsDate start year and year rollover (1900 turns 0, 11, 12, 13)", () =>
        {
            AssertEqual(new DateTime(1900, 1, 1), new GameDate(0).AsDate(1900));
            AssertEqual(new DateTime(1900, 12, 1), new GameDate(11).AsDate(1900));
            AssertEqual(new DateTime(1901, 1, 1), new GameDate(12).AsDate(1900));
            AssertEqual(new DateTime(1901, 2, 1), new GameDate(13).AsDate(1900));
        });

        Test("GameDate.AsDate negative prewarm turns before start year", () =>
        {
            AssertEqual(new DateTime(1899, 12, 1), new GameDate(-1).AsDate(1900));
            AssertEqual(new DateTime(1895, 1, 1), new GameDate(-60).AsDate(1900));
        });

        Test("GameDate.AsDate throws ArgumentOutOfRangeException for StartYear 0", () =>
        {
            AssertThrows<ArgumentOutOfRangeException>(() => new GameDate(0).AsDate(0), "StartYear 0 must throw");
        });

        Test("GameDate.NextTurn mutates receiver in place and returns updated turn; copy is independent", () =>
        {
            var original = new GameDate(0);
            var copy = original;
            int updated = original.NextTurn();
            AssertEqual(1, updated);
            AssertEqual(1, original.Turn);
            AssertEqual(0, copy.Turn, "value-type copy must stay unchanged");
        });

        Test("GameDate.MonthsPassedSince is signed without clamp or abs", () =>
        {
            AssertEqual(12, new GameDate(15).MonthsPassedSince(new GameDate(3)));
            AssertEqual(-12, new GameDate(3).MonthsPassedSince(new GameDate(15)));
            AssertEqual(0, new GameDate(7).MonthsPassedSince(new GameDate(7)));
        });

        Test("GameDate.YearsPassedSince divides signed month diff by 12.0f", () =>
        {
            AssertEqual(1.0f, new GameDate(12).YearsPassedSince(new GameDate(0)));
            AssertEqual(-0.5f, new GameDate(0).YearsPassedSince(new GameDate(6)));
            AssertEqual(1.0f / 12.0f, new GameDate(1).YearsPassedSince(new GameDate(0)));
        });

        Test("GameDate.CompareTo and equality", () =>
        {
            AssertTrue(new GameDate(5).CompareTo(new GameDate(10)) < 0, "5 < 10");
            AssertTrue(new GameDate(10).CompareTo(new GameDate(5)) > 0, "10 > 5");
            AssertEqual(0, new GameDate(5).CompareTo(new GameDate(5)));
            AssertTrue(new GameDate(5) == new GameDate(5), "==");
            AssertTrue(new GameDate(5) != new GameDate(6), "!=");
            AssertEqual(new GameDate(5).GetHashCode(), new GameDate(5).GetHashCode());
        });

        Test("GameDate.Format full date and year-only under non-English thread culture", () =>
        {
            var saved = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                var seenKeys = new List<string>();
                string Localize(string key)
                {
                    seenKeys.Add(key);
                    return key switch
                    {
                        "$month_January" => "Januar",
                        "$month_December" => "Dezember",
                        _ => "#" + key,
                    };
                }

                AssertEqual("Januar 1900", new GameDate(0).Format(1900, Localize));
                AssertEqual("Dezember 1900", new GameDate(11).Format(1900, false, Localize));
                AssertEqual("Januar 1901", new GameDate(12).Format(1900, false, Localize));
                AssertEqual("1901", new GameDate(12).Format(1900, true, Localize));
                // onlyYear must NOT call localize
                AssertEqual(3, seenKeys.Count);
                AssertEqual("$month_January", seenKeys[0]);
                AssertEqual("$month_December", seenKeys[1]);
                AssertEqual("$month_January", seenKeys[2]);
            }
            finally
            {
                CultureInfo.CurrentCulture = saved;
            }
        });

        // --- 2. CampaignDuration ---

        Test("CampaignDuration.ComputeVanilla reproduces strict turn > 12 quirk", () =>
        {
            AssertEqual(new DurationParts(0, 0), CampaignDuration.ComputeVanilla(0));
            AssertEqual(new DurationParts(0, 11), CampaignDuration.ComputeVanilla(11));
            AssertEqual(new DurationParts(0, 12), CampaignDuration.ComputeVanilla(12), "vanilla turn 12 quirk");
            AssertEqual(new DurationParts(1, 1), CampaignDuration.ComputeVanilla(13));
            AssertEqual(new DurationParts(2, 0), CampaignDuration.ComputeVanilla(24));
            AssertEqual(new DurationParts(2, 5), CampaignDuration.ComputeVanilla(29));
            AssertEqual(new DurationParts(0, -1), CampaignDuration.ComputeVanilla(-1));
        });

        Test("CampaignDuration.ComputeOptionalFix isolates turn >= 12 fix separately from vanilla", () =>
        {
            AssertEqual(new DurationParts(0, 0), CampaignDuration.ComputeOptionalFix(0));
            AssertEqual(new DurationParts(0, 11), CampaignDuration.ComputeOptionalFix(11));
            AssertEqual(new DurationParts(1, 0), CampaignDuration.ComputeOptionalFix(12), "fixed turn 12");
            AssertEqual(new DurationParts(1, 1), CampaignDuration.ComputeOptionalFix(13));
            AssertEqual(new DurationParts(2, 0), CampaignDuration.ComputeOptionalFix(24));
            AssertEqual(new DurationParts(0, -1), CampaignDuration.ComputeOptionalFix(-1));
        });

        // --- 3. CampaignPrewarm ---

        Test("CampaignPrewarm default 5.0f gives -60 and sequence -60..-1", () =>
        {
            AssertEqual(5.0f, CampaignPrewarm.DefaultFleetGenerationYears);
            AssertEqual(-60, CampaignPrewarm.ComputeInitialTurn(CampaignPrewarm.DefaultFleetGenerationYears));
            var seq = CampaignPrewarm.PrewarmSequence(5.0f);
            AssertEqual(60, seq.Count);
            AssertEqual(-60, seq[0]);
            AssertEqual(-1, seq[^1]);
        });

        Test("CampaignPrewarm truncation and non-positive values", () =>
        {
            AssertEqual(-18, CampaignPrewarm.ComputeInitialTurn(1.5f));
            AssertEqual(-2, CampaignPrewarm.ComputeInitialTurn(0.2f)); // (int)(2.4f) == 2 -> -2
            AssertEqual(0, CampaignPrewarm.ComputeInitialTurn(0.0f));
            AssertEqual(0, CampaignPrewarm.PrewarmSequence(0.0f).Count);
            AssertEqual(0, CampaignPrewarm.PrewarmSequence(-2.0f).Count);
        });

        // --- 4. CampaignLifecycle ---

        Test("CampaignLifecycle constants and predicates", () =>
        {
            AssertEqual(1890, CampaignLifecycle.MinStartYear);
            AssertEqual(1940, CampaignLifecycle.DefaultMaxStartYear);
            AssertEqual(1960, CampaignLifecycle.FormulasMaxYear);
            AssertEqual(1965, CampaignLifecycle.RetirementYear);

            AssertTrue(!CampaignLifecycle.IsRetirementYear(1900, new GameDate(65 * 12 - 1)), "Dec 1964 < 1965");
            AssertTrue(CampaignLifecycle.IsRetirementYear(1900, new GameDate(65 * 12)), "Jan 1965 >= 1965");
            AssertTrue(CampaignLifecycle.IsRetirementYear(1900, new GameDate(66 * 12)), "1966 >= 1965");

            AssertTrue(CampaignLifecycle.IsCreatingOwnShipsStage(new GameDate(0), true), "turn 0 + createOwnFleet");
            AssertTrue(!CampaignLifecycle.IsCreatingOwnShipsStage(new GameDate(0), false), "turn 0 + !createOwnFleet");
            AssertTrue(!CampaignLifecycle.IsCreatingOwnShipsStage(new GameDate(1), true), "turn 1 + createOwnFleet");

            AssertEqual(1900, CampaignLifecycle.ResolveStartYear(-1));
            AssertEqual(1895, CampaignLifecycle.ResolveStartYear(-1, 1895));
            AssertEqual(1920, CampaignLifecycle.ResolveStartYear(1920));
        });

        // --- 5. LocalizationTable ---

        Test("LocalizationTable two-tier fallback, case sensitivity, pass-through, and missing #tag", () =>
        {
            var active = new Dictionary<string, string[]>
            {
                ["$month_January"] = new[] { "Januar" },
                ["$greeting"] = new[] { "Hallo {0}" },
            };
            var english = new Dictionary<string, string[]>
            {
                ["$month_January"] = new[] { "January" },
                ["$month_February"] = new[] { "February" },
                ["$arg_world"] = new[] { "World" },
            };
            var loc = new LocalizationTable(active, english);

            AssertEqual("Januar", loc.Localize("$month_January"));
            AssertEqual("February", loc.Localize("$month_February"), "falls back to English");
            AssertEqual("#$month_january", loc.Localize("$month_january"), "ordinal case-sensitive miss");
            AssertEqual("#$missing", loc.Localize("$missing"), "double miss prefixes #");
            AssertEqual("plain text", loc.Localize("plain text"), "non-$ passes through");
            AssertEqual("", loc.Localize(""), "empty string passes through");
            AssertEqual("Hallo World", loc.Localize("$greeting;$arg_world"), "inline ; args localize $ parts");
            AssertEqual("Hallo 1900", loc.Localize("$greeting", 1900));
        });

        Test("End-to-end GameDate.Format with LocalizationTable active + fallback + miss", () =>
        {
            var active = new Dictionary<string, string[]>
            {
                ["$month_January"] = new[] { "Janvier" },
            };
            var english = new Dictionary<string, string[]>
            {
                ["$month_January"] = new[] { "January" },
                ["$month_December"] = new[] { "December" },
            };
            var loc = new LocalizationTable(active, english);

            AssertEqual("Janvier 1900", new GameDate(0).Format(1900, k => loc.Localize(k)));
            AssertEqual("December 1900", new GameDate(11).Format(1900, k => loc.Localize(k)));
            AssertEqual("#$month_February 1900", new GameDate(1).Format(1900, k => loc.Localize(k)));
        });

        // --- 6. LanguagePack.Parse / Options ---

        Test("LanguagePack basic: key plus multiple options preserved in order", () =>
        {
            var p = Pack("$k;alpha;beta;gamma");
            AssertSeq(p.Options("$k"), "alpha", "beta", "gamma");
        });

        Test("LanguagePack absent key and empty input return empty list", () =>
        {
            var p = Pack("$k;a");
            AssertSeq(p.Options("$missing"));
            AssertSeq(p.Options(""));
            var empty = LanguagePack.Parse(new StringReader(""));
            AssertSeq(empty.Options("$k"));
            AssertEqual(0, empty.Duplicates.Count);
        });

        Test("LanguagePack key is ordinal, untrimmed and case-sensitive", () =>
        {
            var p = Pack(" $k ;v", "$K;upper", "$k;lower");
            AssertSeq(p.Options(" $k "), "v");
            AssertSeq(p.Options("$k"), "lower");
            AssertSeq(p.Options("$K"), "upper");
            AssertSeq(p.Options("$k "));
            AssertSeq(p.Options(" $k"));
            AssertEqual(0, p.Duplicates.Count, "differing case/whitespace are distinct keys");
        });

        Test("LanguagePack empty and zero-option fields are preserved", () =>
        {
            var p = Pack("a", "b;", "c;;", "d;;x", "e;x;", "f;;;", "g;x;;y");
            AssertSeq(p.Options("a"));
            AssertSeq(p.Options("b"), "");
            AssertSeq(p.Options("c"), "", "");
            AssertSeq(p.Options("d"), "", "x");
            AssertSeq(p.Options("e"), "x", "");
            AssertSeq(p.Options("f"), "", "", "");
            AssertSeq(p.Options("g"), "x", "", "y");
        });

        Test("LanguagePack empty key before semicolon is a key of the empty string", () =>
        {
            var p = Pack(";v");
            AssertSeq(p.Options(""), "v");
        });

        Test("LanguagePack CRLF line endings do not leak CR into last option", () =>
        {
            var p = LanguagePack.Parse(new StringReader("$a;one\r\n$b;two;three\r\n$c\r\n"));
            AssertSeq(p.Options("$a"), "one");
            AssertSeq(p.Options("$b"), "two", "three");
            AssertSeq(p.Options("$c"));
        });

        Test("LanguagePack last line without trailing newline is parsed", () =>
        {
            var p = LanguagePack.Parse(new StringReader("$a;1\n$b;2"));
            AssertSeq(p.Options("$b"), "2");
        });

        // --- 7. LanguagePack escapes ---

        Test("LanguagePack decodes backslash-n, backslash-t and diamond-to-semicolon in values", () =>
        {
            var p = Pack(
                "$n;line1\\nline2",
                "$t;col1\\tcol2",
                "$s;a" + SemiEscape + "b",
                "$all;x\\ny\\tz" + SemiEscape + "w");
            AssertSeq(p.Options("$n"), "line1\nline2");
            AssertSeq(p.Options("$t"), "col1\tcol2");
            AssertSeq(p.Options("$s"), "a;b");
            AssertSeq(p.Options("$all"), "x\ny\tz;w");
        });

        Test("LanguagePack escapes decode per option and repeated/adjacent escapes", () =>
        {
            var p = Pack("$k;a\\nb;\\n\\n;" + SemiEscape + SemiEscape + ";\\t\\t");
            AssertSeq(p.Options("$k"), "a\nb", "\n\n", ";;", "\t\t");
        });

        Test("LanguagePack splits on literal semicolon before decoding diamond", () =>
        {
            var p = Pack("$k;a" + SemiEscape + "b;c");
            AssertEqual(2, p.Options("$k").Count, "diamond must not create an extra option");
            AssertSeq(p.Options("$k"), "a;b", "c");
        });

        Test("LanguagePack decodes only the three escapes; others stay literal", () =>
        {
            var p = Pack("$k;a\\rb;c\\xd;e\\;f;trail\\");
            // "e\;f" splits at the literal ';' leaving a trailing backslash then "f"
            AssertSeq(p.Options("$k"), "a\\rb", "c\\xd", "e\\", "f", "trail\\");
        });

        Test("LanguagePack does not decode escapes in keys", () =>
        {
            var p = Pack("a\\nb;v", "c" + SemiEscape + "d;w");
            AssertSeq(p.Options("a\\nb"), "v");
            AssertSeq(p.Options("a\nb"));
            AssertSeq(p.Options("c" + SemiEscape + "d"), "w");
            AssertSeq(p.Options("c;d"));
        });

        Test("LanguagePack real tab character in value is preserved verbatim", () =>
        {
            var p = Pack("$k;a\tb");
            AssertSeq(p.Options("$k"), "a\tb");
        });

        // --- 8. LanguagePack duplicates / aliases ---

        Test("LanguagePack first key wins and duplicate is recorded with 1-based lines", () =>
        {
            var p = Pack("$k;first", "$other;x", "$k;second");
            AssertSeq(p.Options("$k"), "first");
            AssertEqual(1, p.Duplicates.Count);
            AssertEqual("$k", p.Duplicates[0].Key);
            AssertEqual(1, p.Duplicates[0].FirstLine);
            AssertEqual(3, p.Duplicates[0].DuplicateLine);
        });

        Test("LanguagePack duplicate line numbers count physical lines including blanks", () =>
        {
            var p = Pack("$k;a", "", "$z;1", "$k;b");
            AssertEqual(1, p.Duplicates.Count);
            AssertEqual(1, p.Duplicates[0].FirstLine);
            AssertEqual(4, p.Duplicates[0].DuplicateLine);
        });

        Test("LanguagePack repeated duplicates each reported against first occurrence in order", () =>
        {
            var p = Pack("$k;a", "$m;m1", "$k;b", "$m;m2", "$k;c");
            AssertSeq(p.Options("$k"), "a");
            AssertSeq(p.Options("$m"), "m1");
            AssertEqual(3, p.Duplicates.Count);
            AssertEqual(("$k", 1, 3), (p.Duplicates[0].Key, p.Duplicates[0].FirstLine, p.Duplicates[0].DuplicateLine));
            AssertEqual(("$m", 2, 4), (p.Duplicates[1].Key, p.Duplicates[1].FirstLine, p.Duplicates[1].DuplicateLine));
            AssertEqual(("$k", 1, 5), (p.Duplicates[2].Key, p.Duplicates[2].FirstLine, p.Duplicates[2].DuplicateLine));
        });

        Test("LanguagePack first key wins even with zero options", () =>
        {
            var p = Pack("$k", "$k;real;values");
            AssertSeq(p.Options("$k"));
            AssertEqual(1, p.Duplicates.Count);
            AssertEqual(1, p.Duplicates[0].FirstLine);
            AssertEqual(2, p.Duplicates[0].DuplicateLine);
        });

        Test("LanguagePack duplicate with empty first option still wins over later value", () =>
        {
            var p = Pack("$k;", "$k;later");
            AssertSeq(p.Options("$k"), "");
            AssertEqual(1, p.Duplicates.Count);
        });

        Test("LanguagePack with no duplicates reports an empty Duplicates list", () =>
        {
            var p = Pack("$a;1", "$b;2", "$c;3");
            AssertEqual(0, p.Duplicates.Count);
        });

        // --- 9. LanguagePack immutability ---

        Test("LanguagePack Options and Duplicates expose no mutation path", () =>
        {
            var p = Pack("$k;a;b", "$k;dup");
            var opts = p.Options("$k");
            AssertNotMutable<string>(opts, "x", true);
            AssertSeq(p.Options("$k"), "a", "b");
            AssertNotMutable<string>(p.Options("$absent"), "x", false);
            AssertSeq(p.Options("$absent"));
            var dups = p.Duplicates;
            AssertTrue(dups is not List<DuplicateKey>, "Duplicates must not be List<T>");
            AssertTrue(dups is not DuplicateKey[], "Duplicates must not be array");
            if (dups is ICollection<DuplicateKey> dc)
                AssertTrue(dc.IsReadOnly, "Duplicates ICollection must be read-only");
        });

        Test("LanguagePack instances are independent of each other", () =>
        {
            var a = Pack("$k;from-a");
            var b = Pack("$k;from-b", "$only-b;x");
            AssertSeq(a.Options("$k"), "from-a");
            AssertSeq(a.Options("$only-b"));
            AssertSeq(b.Options("$k"), "from-b");
        });

        // --- 10. LocalizationSession ---

        Test("LocalizationSession starts in English and localizes first option only", () =>
        {
            var en = Pack("$month_January;January;ignored;also-ignored", "$greeting;Hello {0}");
            var s = new LocalizationSession(en);
            AssertEqual("January", s.Localize("$month_January"));
            AssertEqual("Hello 1900", s.Localize("$greeting", 1900));
            AssertEqual("plain text", s.Localize("plain text"));
            AssertEqual("", s.Localize(""));
        });

        Test("LocalizationSession missing tag yields #tag; case-sensitive", () =>
        {
            var s = new LocalizationSession(Pack("$a;A"));
            AssertEqual("#$missing", s.Localize("$missing"));
            AssertEqual("#$A", s.Localize("$A"));
            s.Select(Pack("$b;B"));
            AssertEqual("#$missing", s.Localize("$missing"));
        });

        Test("LocalizationSession Select takes effect immediately and keeps English fallback", () =>
        {
            var en = Pack("$month_January;January", "$month_February;February");
            var fr = Pack("$month_January;Janvier");
            var s = new LocalizationSession(en);
            AssertEqual("January", s.Localize("$month_January"));
            s.Select(fr);
            AssertEqual("Janvier", s.Localize("$month_January"));
            AssertEqual("February", s.Localize("$month_February"), "falls back to English");
            AssertEqual("#$month_March", s.Localize("$month_March"), "double miss");
            s.Select(en);
            AssertEqual("January", s.Localize("$month_January"));
        });

        Test("LocalizationSession switching languages never leaks the previous active pack", () =>
        {
            var en = Pack("$a;en-a", "$b;en-b", "$c;en-c");
            var fr = Pack("$a;fr-a", "$b;fr-b");
            var de = Pack("$a;de-a");
            var s = new LocalizationSession(en);
            s.Select(fr);
            AssertEqual("fr-b", s.Localize("$b"));
            s.Select(de);
            AssertEqual("de-a", s.Localize("$a"));
            AssertEqual("en-b", s.Localize("$b"), "fr must not remain as a fallback layer");
            AssertEqual("en-c", s.Localize("$c"));
        });

        Test("LocalizationSession decoded pack values flow through Localize", () =>
        {
            var s = new LocalizationSession(Pack(
                "$multi;one\\ntwo",
                "$tab;a\\tb",
                "$semi;x" + SemiEscape + "y",
                "$fmt;[{0}]" + SemiEscape + "[{1}]"));
            AssertEqual("one\ntwo", s.Localize("$multi"));
            AssertEqual("a\tb", s.Localize("$tab"));
            AssertEqual("x;y", s.Localize("$semi"));
            AssertEqual("[1];[2]", s.Localize("$fmt", 1, 2));
        });

        Test("LocalizationSession Localize formatting with args in active and fallback", () =>
        {
            var en = Pack("$count;{0} ships", "$pair;{0}-{1}");
            var de = Pack("$count;{0} Schiffe");
            var s = new LocalizationSession(en);
            AssertEqual("3 ships", s.Localize("$count", 3));
            s.Select(de);
            AssertEqual("3 Schiffe", s.Localize("$count", 3));
            AssertEqual("7-8", s.Localize("$pair", 7, 8), "fallback with args");
        });

        Test("LocalizationSession Select does not mutate the packs", () =>
        {
            var en = Pack("$a;en");
            var fr = Pack("$a;fr", "$b;fr-b");
            var s = new LocalizationSession(en);
            s.Select(fr);
            AssertSeq(en.Options("$a"), "en");
            AssertSeq(en.Options("$b"));
            AssertSeq(fr.Options("$a"), "fr");
            AssertEqual(0, en.Duplicates.Count);
            AssertEqual(0, fr.Duplicates.Count);
        });

        Test("LocalizationSession instances are isolated from each other", () =>
        {
            var en = Pack("$a;en");
            var fr = Pack("$a;fr");
            var de = Pack("$a;de");
            var s1 = new LocalizationSession(en);
            var s2 = new LocalizationSession(en);
            s1.Select(fr);
            AssertEqual("fr", s1.Localize("$a"));
            AssertEqual("en", s2.Localize("$a"), "second session unaffected");
            s2.Select(de);
            AssertEqual("fr", s1.Localize("$a"));
            AssertEqual("de", s2.Localize("$a"));
        });

        Test("LocalizationSession selecting the same pack repeatedly is stable", () =>
        {
            var en = Pack("$a;en", "$b;en-b");
            var fr = Pack("$a;fr");
            var s = new LocalizationSession(en);
            s.Select(fr);
            s.Select(fr);
            AssertEqual("fr", s.Localize("$a"));
            AssertEqual("en-b", s.Localize("$b"));
            s.Select(en);
            s.Select(en);
            AssertEqual("en", s.Localize("$a"));
        });

        Test("LocalizationSession first-wins duplicate semantics visible through Localize", () =>
        {
            var s = new LocalizationSession(Pack("$a;first", "$a;second"));
            AssertEqual("first", s.Localize("$a"));
        });

        Test("LocalizationSession.FormatDate uses GameDate formatting with active then English", () =>
        {
            var en = Pack("$month_January;January", "$month_February;February", "$month_December;December");
            var fr = Pack("$month_January;Janvier");
            var s = new LocalizationSession(en);
            AssertEqual("January 1900", s.FormatDate(1900, 0));
            AssertEqual("December 1900", s.FormatDate(1900, 11));
            s.Select(fr);
            AssertEqual("Janvier 1900", s.FormatDate(1900, 0));
            AssertEqual("December 1900", s.FormatDate(1900, 11), "English fallback");
            AssertEqual("Janvier 1901", s.FormatDate(1900, 12), "year rollover");
            AssertEqual("February 1901", s.FormatDate(1900, 13));
            AssertEqual("#$month_March 1900", s.FormatDate(1900, 2), "double miss");
            s.Select(en);
            AssertEqual("January 1900", s.FormatDate(1900, 0));
        });

        Test("LocalizationSession.FormatDate negative prewarm turns and equals GameDate.Format", () =>
        {
            var en = Pack("$month_December;December", "$month_January;January");
            var s = new LocalizationSession(en);
            AssertEqual("December 1899", s.FormatDate(1900, -1));
            AssertEqual("January 1895", s.FormatDate(1900, -60));
            var table = new LocalizationTable(
                new Dictionary<string, string[]>(),
                new Dictionary<string, string[]>
                {
                    ["$month_December"] = new[] { "December" },
                    ["$month_January"] = new[] { "January" },
                });
            AssertEqual(new GameDate(11).Format(1900, k => table.Localize(k)), s.FormatDate(1900, 11));
        });

        Test("LocalizationSession.FormatDate re-reads active pack on every call", () =>
        {
            var en = Pack("$month_January;January");
            var fr = Pack("$month_January;Janvier");
            var de = Pack("$month_January;Januar");
            var s = new LocalizationSession(en);
            AssertEqual("January 1920", s.FormatDate(1920, 0));
            s.Select(fr);
            AssertEqual("Janvier 1920", s.FormatDate(1920, 0));
            s.Select(de);
            AssertEqual("Januar 1920", s.FormatDate(1920, 0));
            AssertEqual("Janvier 1920", new LocalizationSession(fr).FormatDate(1920, 0), "fresh session independent");
        });

        Test("LocalizationSession.FormatDate StartYear 0 propagates ArgumentOutOfRangeException", () =>
        {
            var s = new LocalizationSession(Pack("$month_January;January"));
            AssertThrows<ArgumentOutOfRangeException>(() => s.FormatDate(0, 0), "StartYear 0 must throw");
        });

        Test("Draft snapshots and option arrays are isolated", () =>
        {
            var original = Pack("$a;Original");
            var d = new LanguageDraft(original, original);
            var values = new[] { "Edited", "Other" };
            d.Set("$a", values);
            values[0] = "Mutated";
            var session = d.Preview();
            d.Revert("$a");
            AssertEqual("Edited", session.Localize("$a"));
            AssertEqual("Original", d.Preview().Localize("$a"));
            AssertEqual("", d.OverrideText());
            AssertTrue(d.Undo(), "undo revert");
            AssertSeq(d.Options("$a"), "Edited", "Other");
        });

        Test("Draft history follows edits, not no-ops or failed edits", () =>
        {
            var d = new LanguageDraft(Pack(), Pack("$a;One"));
            AssertTrue(!d.Undo() && !d.Redo(), "empty history");
            d.Set("$a", "Two");
            d.Set("$new", "");
            d.Undo();
            d.Set("$a", "Two");
            AssertThrows<ArgumentException>(() => d.Set("$a", "◙"), "reserved escape");
            AssertTrue(d.CanRedo && d.Redo(), "redo still available");
            AssertSeq(d.Options("$new"), "");
            d.Undo();
            d.Set("$a", "One");
            AssertTrue(!d.CanRedo && d.CanUndo, "new branch");
            AssertEqual("", d.OverrideText());
        });

        Test("Draft exports only changed keys in ordinal order with reversible escapes", () =>
        {
            var d = new LanguageDraft(Pack(), Pack("$old;Unchanged"));
            d.Set("$z", "a;b\nc\td", "");
            d.Set("$a", "x");
            AssertEqual("$a;x\n$z;a◙b\\nc\\td;\n", d.OverrideText());
            AssertSeq(d.Snapshot().Options("$z"), "a;b\nc\td", "");
            AssertSeq(d.ChangedKeys.ToArray(), "$a", "$z");
        });

        Test("Draft rejects unrepresentable input atomically", () =>
        {
            var d = new LanguageDraft(Pack(), Pack());
            foreach (string key in new[] { "", "two;keys", "bad\nline", "bad\rline" })
                AssertThrows<ArgumentException>(() => d.Set(key, "v"), "key");
            foreach (string value in new[] { "raw\\n", "raw\\t", "carriage\r", "◙" })
                AssertThrows<ArgumentException>(() => d.Set("$a", value), "value");
            AssertThrows<ArgumentException>(() => d.Set("$a"), "no options");
            AssertTrue(!d.CanUndo && !d.ChangedKeys.Any(), "no changes");
        });

        Test("Draft validation and fallback follow undo", () =>
        {
            var d = new LanguageDraft(Pack("$a;Hello {0}"), Pack());
            AssertEqual("missing-translation", d.Validate().Single().Code);
            d.Set("$a", "Hallo {1}");
            AssertEqual("placeholder-mismatch", d.Validate().Single().Code);
            d.Set("$a", "Hallo {0}");
            AssertEqual(0, d.Validate().Count);
            AssertEqual("Hallo Ada", d.Preview().Localize("$a;Ada"));
            d.Undo();
            d.Undo();
            AssertEqual("Hello Ada", d.Preview().Localize("$a;Ada"));
        });

        Test("Draft ReopenOverlay restores prior edits on top of original baseline without mutating baselines", () =>
        {
            var en = Pack("$a;Hello", "$b;World", "$c;Keep");
            var de = Pack("$a;Hallo", "$b;Welt", "$c;Bleibt");
            var overlay = Pack("$a;Servus", "$c;Bleibt", "$new;Extra");

            var reopened = LanguageDraft.ReopenOverlay(en, de, overlay);
            AssertSeq(reopened.ChangedKeys.ToArray(), "$a", "$new");
            AssertSeq(reopened.Options("$a"), "Servus");
            AssertSeq(reopened.Options("$b"), "Welt");
            AssertSeq(reopened.Options("$c"), "Bleibt");
            AssertSeq(reopened.Options("$new"), "Extra");
            AssertEqual("Servus", reopened.Preview().Localize("$a"));

            // Reverting a reopened key restores the active baseline and supports undo.
            reopened.Revert("$a");
            AssertSeq(reopened.Options("$a"), "Hallo");
            AssertTrue(reopened.CanUndo, "revert is undoable");
            reopened.Undo();
            AssertSeq(reopened.Options("$a"), "Servus");

            // Original baseline packs remain completely untouched.
            AssertSeq(de.Options("$a"), "Hallo");
            AssertSeq(en.Options("$a"), "Hello");
        });

        Console.WriteLine($"UadCalendar.Tests: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }
}

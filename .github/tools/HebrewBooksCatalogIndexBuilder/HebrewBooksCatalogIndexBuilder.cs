// Rebuilds the catalog indexes in HebrewBooksCatalog.db, then runs search and letter-jump smoke
// checks (counts only). Usage: HebrewBooksCatalogIndexBuilder <path to HebrewBooksCatalog.db>
using System.Diagnostics;
using KitveiHakodesh.Core.HebrewBooks;

string db = args[0];
long before = new FileInfo(db).Length;
var sw = Stopwatch.StartNew();
bool rebuilt = HebrewBooksCatalogDbQueries.BuildSearchIndex(db);
Console.WriteLine(rebuilt
    ? $"INDEX built in {sw.ElapsedMilliseconds} ms, size {before} -> {new FileInfo(db).Length}"
    : $"INDEX already up to date ({sw.ElapsedMilliseconds} ms)");

var queries = new HebrewBooksCatalogDbQueries(db);
// Hebrew samples as escapes: a short word, a two-word title, a quoted abbreviation.
foreach (var q in new[] { "\u05E9\u05D5", "\u05E9\u05D5\u05DC\u05D7\u05DF \u05E2\u05E8\u05D5\u05DA", "\u05E9\u05D5\"\u05E2" })
{
    sw.Restart();
    int hits = queries.Search(q, null, 100000).Count;
    Console.WriteLine($"SMOKE words={q.Split(' ').Length} hits={hits} ms={sw.ElapsedMilliseconds}");
    if (hits == 0) { Console.Error.WriteLine("Smoke search found nothing"); return 1; }
}

int? previousLetterRank = null;
foreach (char letter in "\u05D0\u05D1\u05D2\u05D3\u05D4\u05D5\u05D6\u05D7\u05D8\u05D9\u05DB\u05DC\u05DE\u05E0\u05E1\u05E2\u05E4\u05E6\u05E7\u05E8\u05E9\u05EA")
{
    var page = queries.BrowseStartingAtLetter(letter.ToString(), 1);
    if (page.StartRank is null || page.Books.Count != 1
        || (previousLetterRank.HasValue && page.StartRank.Value < previousLetterRank.Value))
    {
        Console.Error.WriteLine($"Letter jump failed for U+{(int)letter:X4}");
        return 1;
    }
    previousLetterRank = page.StartRank;
}

var kafPage = queries.BrowseStartingAtLetter("\u05DB", 1);
var finalKafPage = queries.BrowseStartingAtLetter("\u05DA", 1);
if (kafPage.StartRank != finalKafPage.StartRank)
{
    Console.Error.WriteLine("Final-letter jump did not normalize to its base letter");
    return 1;
}
Console.WriteLine($"SMOKE letter jumps=22 final-letter alias=ok");
return 0;

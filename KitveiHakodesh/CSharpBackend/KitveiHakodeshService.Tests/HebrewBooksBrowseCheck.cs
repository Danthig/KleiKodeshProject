using KitveiHakodesh.Core.HebrewBooks;
using KitveiHakodeshService.HebrewBooks;
using Microsoft.Data.Sqlite;

namespace KitveiHakodeshService.Tests;

internal static class HebrewBooksBrowseCheck
{
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
        if (!ok) _failures++;
    }

    public static int Run()
    {
        _failures = 0;
        string directory = Path.Combine(AppContext.BaseDirectory, "hebrewbooks-browse-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            CheckPeriodicalGrouping(Path.Combine(directory, "catalog.db"));
            CheckGroupRootAvailability();
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch { /* scratch */ }
        }

        Console.WriteLine(_failures == 0 ? "hebrewbooks browse selftest: PASS" : $"hebrewbooks browse selftest: {_failures} FAILURES");
        return _failures;
    }

    private static void CheckPeriodicalGrouping(string path)
    {
        using (var connection = new SqliteConnection("Data Source=" + path))
        {
            connection.Open();
            using var create = connection.CreateCommand();
            create.CommandText = """
                CREATE TABLE hebrewBooks (
                    id INTEGER PRIMARY KEY,
                    title TEXT NOT NULL,
                    author TEXT,
                    placeOfPublication TEXT,
                    year TEXT,
                    pageCount INTEGER,
                    categories TEXT
                );
                """;
            create.ExecuteNonQuery();

            using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO hebrewBooks (id, title, author, year, categories)
                VALUES (@id, @title, @author, 'תשס״ג', 'ירחון');
                """;
            var id = insert.Parameters.Add("@id", SqliteType.Integer);
            var title = insert.Parameters.Add("@title", SqliteType.Text);
            var author = insert.Parameters.Add("@author", SqliteType.Text);
            for (int issue = 1; issue <= 22; issue++)
            {
                id.Value = issue;
                title.Value = $"התקשרות No. {issue} Kislev 5763";
                author.Value = "צעירי אגודת חב״ד באה״ק";
                insert.ExecuteNonQuery();
            }
            id.Value = 23;
            title.Value = "התקשרות No. 23 Kislev 5763";
            author.Value = "מחבר אחר";
            insert.ExecuteNonQuery();

            string[] partTitles =
            [
                "ספר לדוגמה",
                "ספר לדוגמה - חלק א",
                "ספר לדוגמה - חלק ב - מהדורה מתוקנת",
                "ספר לדוגמה Vol.1",
                "ספר לדוגמה מהדורה חדשה",
                "ספר לדוגמה חלק ג",
            ];
            string[] partAuthors =
            [
                "מחבר א",
                "מחבר א",
                "מחבר א",
                "מחבר א",
                "מחבר א",
                "מחבר אחר",
            ];
            for (int i = 0; i < partTitles.Length; i++)
            {
                id.Value = 24 + i;
                title.Value = partTitles[i];
                author.Value = partAuthors[i];
                insert.ExecuteNonQuery();
            }
        }

        HebrewBooksCatalogDbQueries.BuildSearchIndex(path);
        var page = new HebrewBooksCatalogDbQueries(path).Browse(null, 100);
        var group = page.Books.Select(book => book.GroupBooks)
            .FirstOrDefault(books => books?.Count == 22);
        Check(group is not null, "catalog browse groups all 22 numbered issues by title and author");
        Check(group?.Select(book => book.Id).Distinct().Count() == 22, "periodical group contains each issue exactly once");
        Check(group?.All(book => book.Author == "צעירי אגודת חב״ד באה״ק") == true, "periodical grouping does not include a different author");

        var partGroup = page.Books.Select(book => book.GroupBooks)
            .FirstOrDefault(books => books?.Count == 4);
        Check(partGroup?.Select(book => book.Id).Order().SequenceEqual([24, 25, 26, 27]) == true,
            "part and volume markers group by unchanged title base and author");
        Check(partGroup?.Select(book => book.Title).Order(StringComparer.Ordinal)
            .SequenceEqual(["ספר לדוגמה", "ספר לדוגמה - חלק א", "ספר לדוגמה - חלק ב - מהדורה מתוקנת", "ספר לדוגמה Vol.1"]) == true,
            "grouped books retain their original catalog titles");
    }

    private static void CheckGroupRootAvailability()
    {
        var root = new HebrewBook { Id = 1 };
        var groupedRoot = new HebrewBook { Id = 1 };
        var child = new HebrewBook { Id = 2 };
        root.GroupBooks = [groupedRoot, child];
        var checkedIds = new List<int>();

        HebrewBooksService.StampBrowseLocalFiles([root], id =>
        {
            checkedIds.Add(id);
            return true;
        });

        Check(root.HasLocalFile && groupedRoot.HasLocalFile, "the grouped root retains its offline-file status");
        Check(child.HasLocalFile, "other grouped editions receive their offline-file status");
        Check(checkedIds.SequenceEqual([1, 2]), "the root file is checked only once");
    }
}

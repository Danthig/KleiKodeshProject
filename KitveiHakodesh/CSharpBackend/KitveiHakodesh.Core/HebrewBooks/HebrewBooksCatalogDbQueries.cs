using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Data.Sqlite;
using KitveiHakodesh.Core.Common;
using KitveiHakodesh.Core.SeforimDbCatalog;

namespace KitveiHakodesh.Core.HebrewBooks
{
    /// <summary>
    /// Searches the bundled HebrewBooks catalog — a listing of what exists upstream on
    /// hebrewbooks.org, not of what is on this machine. Downloading a listed book is
    /// <see cref="HebrewBooksDownloader"/>'s job; these two are split because searching a
    /// local file and fetching over the network are not the same work.
    ///
    /// Schema: hebrewBooks(id, title, author, placeOfPublication, year, pageCount, categories)
    /// plus a one-row _metadata table. Opened read-only. Kept current by the private
    /// KleiKodesh/HebrewBooksCatalog repo, whose monthly workflow commits the refreshed file here.
    ///
    /// Search reads the word index hebrewBooksSearch (see BuildSearchIndex); a small DB, so its
    /// SQL consts stay atop this file (project rule 5).
    /// </summary>
    public sealed class HebrewBooksCatalogDbQueries
    {
        public const int DefaultSearchLimit = 200;

        private const string SelectColumns =
            "SELECT id, title, author, placeOfPublication, year, pageCount, categories FROM hebrewBooks";

        /// <summary>
        /// The word index over each book's title, author and categories, AFTER the catalog
        /// tokenizer (abbreviations expanded, punctuation and vowel points dropped, lowercased):
        /// contentless; rowid = the book's place in global Hebrew-first title order
        /// (<see cref="OrderTable"/>), so the first hits by title are the smallest rowids and
        /// no hit list is ever sorted.
        /// Tokenizer 'ascii' splits only at the spaces between our tokens. Built by
        /// <see cref="BuildSearchIndex"/> in CI whenever the catalog or the tokenizer changes
        /// (.github/workflows/hebrewbooks-catalog-index.yml).
        /// </summary>
        private const string SearchTable = "hebrewBooksSearch";

        /// <summary>rank (= the index rowid, Hebrew-first title order) -> book id.</summary>
        private const string OrderTable = "hebrewBooksSearchOrder";

        /// <summary>Every distinct index word, as a plain table: scanning it for a fragment is
        /// several times faster than reading the same list through fts5vocab.</summary>
        private const string WordsTable = "hebrewBooksSearchWords";

        private const string LetterRanksTable = "hebrewBooksSearchLetters";

        private const string CreateSearchTablesSql =
            "DROP TABLE IF EXISTS " + SearchTable + ";"
            + "DROP TABLE IF EXISTS " + OrderTable + ";"
            + "DROP TABLE IF EXISTS " + WordsTable + ";"
            + "CREATE VIRTUAL TABLE " + SearchTable + " USING fts5(text, content='', detail=none, tokenize='ascii');"
            + "CREATE TABLE " + OrderTable + "(rank INTEGER PRIMARY KEY, id INTEGER NOT NULL);"
            + "CREATE TABLE " + WordsTable + "(word TEXT NOT NULL)";

        private const string CreateLetterRanksTableSql =
            "DROP TABLE IF EXISTS " + LetterRanksTable + ";"
            + "CREATE TABLE " + LetterRanksTable + "(letter TEXT PRIMARY KEY, rank INTEGER NOT NULL)";

        private const string InsertLetterRankSql =
            "INSERT INTO " + LetterRanksTable + "(letter, rank) VALUES (@letter, @rank)";

        private const string SelectLetterRankSql =
            "SELECT rank FROM " + LetterRanksTable + " WHERE letter >= @letter ORDER BY letter LIMIT 1";

        private const string SelectLastLetterRankSql =
            "SELECT rank FROM " + LetterRanksTable + " ORDER BY rank DESC LIMIT 1";

        private const string InsertSearchRowSql =
            "INSERT INTO " + SearchTable + "(rowid, text) VALUES (@rank, @text);"
            + "INSERT INTO " + OrderTable + "(rank, id) VALUES (@rank, @id)";

        private const string FillWordsTableSql =
            "CREATE VIRTUAL TABLE temp.buildWords USING fts5vocab(main, " + SearchTable + ", row);"
            + "INSERT INTO " + WordsTable + "(word) SELECT term FROM temp.buildWords;"
            + "DROP TABLE temp.buildWords";

        private const string SearchTextExpression =
            "coalesce(title,'') || ' ' || coalesce(author,'') || ' ' || coalesce(categories,'')";

        /// <summary>Source rows; BuildSearchIndex applies the global Hebrew-first title order.</summary>
        private const string SelectSearchTextSourceSql =
            "SELECT id, coalesce(title,''), " + SearchTextExpression + " FROM hebrewBooks";

        private const string OptimizeSearchTableSql =
            "INSERT INTO " + SearchTable + "(" + SearchTable + ") VALUES('optimize')";

        /// <summary>One row: a hash of the text the word index was built from, so CI rebuilds (and
        /// commits the binary DB) only when that text changed - a rebuild is never byte-identical.</summary>
        private const string SourceHashTable = "hebrewBooksSearchSource";

        private const string SelectSourceHashSql =
            "SELECT hash FROM " + SourceHashTable + " WHERE (SELECT count(*) FROM sqlite_master WHERE name = '" + WordsTable + "') = 1";

        private const string SourceHashTableExistsSql =
            "SELECT count(*) FROM sqlite_master WHERE name = '" + SourceHashTable + "'";

        private const string LetterRanksTableExistsSql =
            "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = '" + LetterRanksTable + "'";

        private const string StoreSourceHashSql =
            "DROP TABLE IF EXISTS " + SourceHashTable + ";"
            + "CREATE TABLE " + SourceHashTable + "(hash TEXT NOT NULL);"
            + "INSERT INTO " + SourceHashTable + "(hash) VALUES (@hash)";

        /// <summary>The index's per-word book list (fts5vocab), per connection.</summary>
        private const string CreateWordBooksTableSql =
            "CREATE VIRTUAL TABLE IF NOT EXISTS temp.searchWordBooks USING fts5vocab(main, " + SearchTable + ", instance)";

        private const string SelectWordsContainingSql =
            "SELECT word FROM " + WordsTable + " WHERE instr(word, @fragment) > 0";

        private const string SelectBooksMatchingSql =
            "SELECT rowid FROM " + SearchTable + " WHERE " + SearchTable + " MATCH @match";

        private const string SelectBooksWithWordContainingSql =
            "SELECT DISTINCT doc FROM temp.searchWordBooks WHERE instr(term, @fragment) > 0";

        private const string SelectBooksByRankSql =
            "SELECT h.id, h.title, h.author, h.placeOfPublication, h.year, h.pageCount, h.categories"
            + " FROM " + OrderTable + " o JOIN hebrewBooks h ON h.id = o.id"
            + " WHERE o.rank IN (SELECT value FROM json_each(@ranks)) ORDER BY o.rank";

        private const string SelectCatalogPageSql =
            "SELECT o.rank, h.id, h.title, h.author, h.placeOfPublication, h.year, h.pageCount, h.categories"
            + " FROM " + OrderTable + " o JOIN hebrewBooks h ON h.id = o.id"
            + " ORDER BY o.rank LIMIT @take";

        private const string SelectCatalogPageAfterRankSql =
            "SELECT o.rank, h.id, h.title, h.author, h.placeOfPublication, h.year, h.pageCount, h.categories"
            + " FROM " + OrderTable + " o JOIN hebrewBooks h ON h.id = o.id"
            + " WHERE o.rank > @afterRank ORDER BY o.rank LIMIT @take";

        private const string SelectBooksByTitleAuthorSql =
            "SELECT o.rank, h.id, h.title, h.author, h.placeOfPublication, h.year, h.pageCount, h.categories"
            + " FROM hebrewBooks h JOIN " + OrderTable + " o ON o.id = h.id"
            + " WHERE trim(h.author) = trim(@author) COLLATE NOCASE"
            + " AND (trim(h.title) = trim(@title) COLLATE NOCASE"
            + " OR trim(h.title) LIKE @issuePattern ESCAPE '\\' COLLATE NOCASE"
            + " OR trim(h.title) LIKE @hebrewPartPattern ESCAPE '\\' COLLATE NOCASE"
            + " OR trim(h.title) LIKE @hebrewVolumePattern ESCAPE '\\' COLLATE NOCASE"
            + " OR trim(h.title) LIKE @englishPartPattern ESCAPE '\\' COLLATE NOCASE"
            + " OR trim(h.title) LIKE @englishVolumePattern ESCAPE '\\' COLLATE NOCASE"
            + " OR trim(h.title) LIKE @englishVolumeWordPattern ESCAPE '\\' COLLATE NOCASE)"
            + " ORDER BY o.rank";

        private const string CreateTitleAuthorIndexSql =
            "CREATE INDEX IF NOT EXISTS idx_hebrewBooks_title_author"
            + " ON hebrewBooks(trim(title) COLLATE NOCASE, trim(author) COLLATE NOCASE)";

        private const string SelectSearchTextByRankSql =
            "SELECT o.rank, " + SearchTextExpression
            + " FROM " + OrderTable + " o JOIN hebrewBooks h ON h.id = o.id"
            + " WHERE o.rank IN (SELECT value FROM json_each(@ranks))";

        /// <summary>A fragment inside more index words than this (a 1-2 letter fragment) reads its
        /// books from the per-word book list instead of one MATCH over a huge OR.</summary>
        private const int MaxMatchWords = 200;

        /// <summary>Narrowing checks the previous hits in C# (tokenizing their text) only up to
        /// this many; past it the index is faster.</summary>
        private const int MaxNarrowCandidates = 5000;

        /// <summary>RULE: 1-2 letters match word starts only, never capped (<see cref="Common.ShortSearchWordRule"/>).</summary>
        internal static bool IsWordStartOnly(string fragment) => Common.ShortSearchWordRule.IsWordStartOnly(fragment);

        /// <summary>The fragment's match test on one index word (see <see cref="Common.ShortSearchWordRule"/>).</summary>
        internal static bool WordMatches(string word, string fragment)
            => IsWordStartOnly(fragment)
                ? word.StartsWith(fragment, StringComparison.Ordinal)
                : word.Contains(fragment, StringComparison.Ordinal);

        private readonly string _databasePath;

        public HebrewBooksCatalogDbQueries(string databasePath)
        {
            if (string.IsNullOrWhiteSpace(databasePath))
                throw new ArgumentException("databasePath is required", nameof(databasePath));

            _databasePath = databasePath;
        }

        /// <summary>
        /// Finds the bundled catalog (HebrewBooks\HebrewBooksCatalog.db in the output, shipped
        /// as Content by this project), or null if it is not installed.
        /// </summary>
        public static string? Locate() =>
            AppFileLocator.FindFile(Path.Combine("HebrewBooks", "HebrewBooksCatalog.db"));

        public string DatabasePath => _databasePath;

        /// <summary>False when no catalog is installed. <see cref="Search"/> returns empty
        /// rather than throwing in that case; the catalog is optional data, not a broken app.</summary>
        public bool IsAvailable => File.Exists(_databasePath);

        /// <summary>
        /// Books whose title, author or categories contain EVERY word of the query.
        /// Sorted Hebrew-first by title, capped at <paramref name="limit"/>.
        ///
        /// With a <paramref name="session"/> (search-as-you-type), a query that only narrows the
        /// session's previous one (see <see cref="Narrows"/>) checks just the previous hits instead
        /// of the whole catalog; the result is exactly what a fresh search returns.
        ///
        /// When <paramref name="localFolder"/> is given, each result is stamped with whether
        /// {id}.pdf is already sitting there — one <c>File.Exists</c> per row, which is why
        /// the limit exists. Throws <see cref="OperationCanceledException"/> once
        /// <paramref name="ct"/> is cancelled (checked between index lookups and result rows).
        /// </summary>
        public List<HebrewBook> Search(string query, string? localFolder = null, int limit = DefaultSearchLimit,
            CancellationToken ct = default, HebrewBooksCatalogSearchSession? session = null)
        {
            var books = new List<HebrewBook>();
            if (!IsAvailable || string.IsNullOrWhiteSpace(query)) return books;

            // Same abbreviation logic as the catalog search: the query side OR-expands every
            // abbreviation's alternatives, the rows were tokenized by the catalog's index
            // tokenizer when the word index was built, so "שו"ע" finds "שולחן ערוך" and back.
            var tokens = SeforimDbCatalogTextNormalizer.TokenizeQuery(query);
            if (tokens.Count == 0) return books;

            if (limit <= 0) limit = DefaultSearchLimit;

            using var connection = SqliteConnectionFactory.OpenCorpusRead(_databasePath);

            HashSet<int>? previous = session?.HitsNarrowedBy(tokens);
            HashSet<int> matches = previous != null && previous.Count <= MaxNarrowCandidates
                ? FilterCandidates(connection, previous, tokens, ct)
                : SearchIndex(connection, tokens, ct);
            session?.Remember(tokens, matches);
            if (matches.Count == 0) return books;

            // Ranks use the catalog's global Hebrew-first title order.
            var page = new List<int>(matches);
            page.Sort();
            if (page.Count > limit) page.RemoveRange(limit, page.Count - limit);

            bool stampLocalFiles = !string.IsNullOrWhiteSpace(localFolder);

            using var command = connection.CreateCommand();
            command.CommandText = SelectBooksByRankSql;
            command.Parameters.AddWithValue("@ranks", "[" + string.Join(",", page) + "]");

            ct.ThrowIfCancellationRequested();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                var book = new HebrewBook
                {
                    Id = reader.GetInt32(0),
                    Title = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    Author = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    PrintingPlace = reader.IsDBNull(3) ? "" : reader.GetString(3),
                    PrintingYear = reader.IsDBNull(4) ? "" : reader.GetString(4),
                    Pages = reader.IsDBNull(5) ? (int?)null : reader.GetInt32(5),
                    Categories = reader.IsDBNull(6) ? "" : reader.GetString(6),
                };

                if (stampLocalFiles)
                {
                    try { book.HasLocalFile = File.Exists(Path.Combine(localFolder!, book.Id + ".pdf")); }
                    catch { /* disconnected drive or permission — leave it false */ }
                }

                books.Add(book);
            }

            return books;
        }

        /// <summary>
        /// Reads one globally ordered window of the bundled catalog. The cursor is the last rank
        /// returned by the preceding window, so browsing never loads the full catalog.
        /// </summary>
        public (List<HebrewBook> Books, int? NextRank) Browse(int? afterRank, int limit = 100,
            CancellationToken ct = default)
        {
            var books = new List<HebrewBook>();
            if (!IsAvailable) return (books, null);

            int pageSize = limit <= 0 ? 100 : Math.Min(limit, 200);
            using var connection = SqliteConnectionFactory.OpenCorpusRead(_databasePath);
            using var command = connection.CreateCommand();
            command.CommandText = afterRank.HasValue ? SelectCatalogPageAfterRankSql : SelectCatalogPageSql;
            if (afterRank.HasValue) command.Parameters.AddWithValue("@afterRank", afterRank.Value);
            command.Parameters.AddWithValue("@take", pageSize + 1);

            int? nextRank = null;
            int readCount = 0;
            int lastRank = 0;
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    if (readCount == pageSize)
                    {
                        nextRank = lastRank;
                        break;
                    }

                    int rank = reader.GetInt32(0);
                    books.Add(new HebrewBook
                    {
                        Id = reader.GetInt32(1),
                        Title = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        Author = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        PrintingPlace = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        PrintingYear = reader.IsDBNull(5) ? "" : reader.GetString(5),
                        Pages = reader.IsDBNull(6) ? (int?)null : reader.GetInt32(6),
                        Categories = reader.IsDBNull(7) ? "" : reader.GetString(7),
                    });
                    lastRank = rank;
                    readCount++;
                }
            }

            AttachGroupBooks(connection, books, ct);
            return (books, nextRank);
        }

        /// <summary>Reads the window containing this letter's first catalog row, or the nearest
        /// later letter; if none exists, it uses the last available Hebrew letter.</summary>
        public (List<HebrewBook> Books, int? NextRank, int? StartRank) BrowseStartingAtLetter(
            string letter, int limit = 100, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(letter) || letter.Length != 1)
                throw new ArgumentException("A single Hebrew letter is required.", nameof(letter));

            string normalizedLetter = NormalizeHebrewCatalogLetter(letter[0]);
            if (normalizedLetter.Length == 0)
                throw new ArgumentException("A Hebrew letter is required.", nameof(letter));
            if (!IsAvailable) return (new List<HebrewBook>(), null, null);

            int pageSize = limit <= 0 ? 100 : Math.Min(limit, 200);
            int? firstLetterRank;
            using (var connection = SqliteConnectionFactory.OpenCorpusRead(_databasePath))
            using (var command = connection.CreateCommand())
            {
                command.CommandText = SelectLetterRankSql;
                command.Parameters.AddWithValue("@letter", normalizedLetter);
                object? result = command.ExecuteScalar();
                if (result is not null && result is not DBNull)
                {
                    firstLetterRank = Convert.ToInt32(result, CultureInfo.InvariantCulture);
                }
                else
                {
                    command.Parameters.Clear();
                    command.CommandText = SelectLastLetterRankSql;
                    result = command.ExecuteScalar();
                    firstLetterRank = result is null || result is DBNull
                        ? null
                        : Convert.ToInt32(result, CultureInfo.InvariantCulture);
                }
            }

            if (!firstLetterRank.HasValue) return (new List<HebrewBook>(), null, null);

            int startRank = ((firstLetterRank.Value - 1) / pageSize) * pageSize + 1;
            var page = Browse(startRank - 1, pageSize, ct);
            return (page.Books, page.NextRank, startRank);
        }

        /// <summary>
        /// Ranks of the books that have, for EVERY query token, one alternative whose every word
        /// is inside one of the book's index words (what LIKE '%word%' did on the tokenized row).
        /// </summary>
        private static HashSet<int> SearchIndex(SqliteConnection connection,
            List<SeforimDbCatalogTextNormalizer.QueryToken> tokens, CancellationToken ct)
        {
            HashSet<int>? matches = null;
            foreach (var token in tokens)
            {
                var tokenBooks = new HashSet<int>();
                foreach (var alternative in token.Alternatives)
                {
                    HashSet<int>? alternativeBooks = null;
                    foreach (var word in alternative)
                    {
                        ct.ThrowIfCancellationRequested();
                        var wordBooks = BooksWithWordContaining(connection, word);
                        if (alternativeBooks == null) alternativeBooks = wordBooks;
                        else alternativeBooks.IntersectWith(wordBooks);
                        if (alternativeBooks.Count == 0) break;
                    }
                    if (alternativeBooks != null) tokenBooks.UnionWith(alternativeBooks);
                }
                if (matches == null) matches = tokenBooks;
                else matches.IntersectWith(tokenBooks);
                if (matches.Count == 0) break;
            }
            return matches ?? new HashSet<int>();
        }

        /// <summary>
        /// The <paramref name="candidates"/> (ranks) that match <paramref name="tokens"/>: each
        /// candidate's text tokenized here by the same tokenizer the index was built with, then
        /// the same rule as <see cref="SearchIndex"/>.
        /// </summary>
        private static HashSet<int> FilterCandidates(SqliteConnection connection, HashSet<int> candidates,
            List<SeforimDbCatalogTextNormalizer.QueryToken> tokens, CancellationToken ct)
        {
            var matches = new HashSet<int>();
            if (candidates.Count == 0) return matches;

            using var command = connection.CreateCommand();
            command.CommandText = SelectSearchTextByRankSql;
            command.Parameters.AddWithValue("@ranks", "[" + string.Join(",", candidates) + "]");
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                var words = SeforimDbCatalogTextNormalizer.Tokenize(reader.GetString(1));
                if (MatchesAllTokens(words, tokens)) matches.Add(reader.GetInt32(0));
            }
            return matches;
        }

        private static bool MatchesAllTokens(List<string> words, List<SeforimDbCatalogTextNormalizer.QueryToken> tokens)
        {
            foreach (var token in tokens)
            {
                bool tokenMatched = false;
                foreach (var alternative in token.Alternatives)
                {
                    bool all = true;
                    foreach (var fragment in alternative)
                        if (!AnyWordContains(words, fragment)) { all = false; break; }
                    if (all) { tokenMatched = true; break; }
                }
                if (!tokenMatched) return false;
            }
            return true;
        }

        private static bool AnyWordContains(List<string> words, string fragment)
        {
            foreach (var word in words)
                if (WordMatches(word, fragment)) return true;
            return false;
        }

        /// <summary>Ranks of the books with an index word that contains <paramref name="fragment"/>
        /// (starts with it, for 1-2 letters: <see cref="Common.ShortSearchWordRule"/>).</summary>
        private static HashSet<int> BooksWithWordContaining(SqliteConnection connection, string fragment)
        {
            var books = new HashSet<int>();
            if (IsWordStartOnly(fragment))
            {
                // 1-2 letters: the words that START with it, one FTS5 prefix query.
                using var prefix = connection.CreateCommand();
                prefix.CommandText = SelectBooksMatchingSql;
                prefix.Parameters.AddWithValue("@match", "\"" + fragment.Replace("\"", "\"\"") + "\"*");
                using var prefixReader = prefix.ExecuteReader();
                while (prefixReader.Read()) books.Add(prefixReader.GetInt32(0));
                return books;
            }
            var words = new List<string>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = SelectWordsContainingSql;
                command.Parameters.AddWithValue("@fragment", fragment);
                using var reader = command.ExecuteReader();
                while (reader.Read()) words.Add(reader.GetString(0));
            }
            if (words.Count == 0) return books;

            using var lookup = connection.CreateCommand();
            if (words.Count <= MaxMatchWords)
            {
                var quoted = new StringBuilder();
                foreach (var word in words)
                {
                    if (quoted.Length > 0) quoted.Append(" OR ");
                    quoted.Append('"').Append(word.Replace("\"", "\"\"")).Append('"');
                }
                lookup.CommandText = SelectBooksMatchingSql;
                lookup.Parameters.AddWithValue("@match", quoted.ToString());
            }
            else
            {
                using (var create = connection.CreateCommand())
                {
                    create.CommandText = CreateWordBooksTableSql;
                    create.ExecuteNonQuery();
                }
                lookup.CommandText = SelectBooksWithWordContainingSql;
                lookup.Parameters.AddWithValue("@fragment", fragment);
            }
            using (var reader = lookup.ExecuteReader())
                while (reader.Read()) books.Add(reader.GetInt32(0));
            return books;
        }

        /// <summary>
        /// (Re)builds the catalog's word, title-author, and letter-rank indexes. The word index
        /// contains each book's title, author and categories through the catalog tokenizer.
        /// Run by CI after catalog or tokenizer changes (HebrewBooksCatalogIndexBuilder); the
        /// app only reads the result. Returns false and leaves the file untouched when all
        /// catalog indexes are up to date.
        /// </summary>
        public static bool BuildSearchIndex(string databasePath)
        {
            using var connection = new SqliteConnection("Data Source=" + databasePath);
            connection.Open();

            bool titleAuthorIndexExists;
            using (var checkIndex = connection.CreateCommand())
            {
                checkIndex.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'index' AND name = 'idx_hebrewBooks_title_author'";
                titleAuthorIndexExists = Convert.ToInt64(checkIndex.ExecuteScalar()) == 1;
            }

            using (var index = connection.CreateCommand())
            {
                index.CommandText = CreateTitleAuthorIndexSql;
                index.ExecuteNonQuery();
            }

            bool letterRanksTableExists;
            using (var checkIndex = connection.CreateCommand())
            {
                checkIndex.CommandText = LetterRanksTableExistsSql;
                letterRanksTableExists = Convert.ToInt64(checkIndex.ExecuteScalar()) == 1;
            }

            // Materialize the rows once during index construction so browse pages share one
            // deterministic Hebrew-first order instead of sorting each page independently.
            var rows = new List<(long Id, string Title, string SortTitle, string Text)>();
            using (var select = connection.CreateCommand())
            {
                select.CommandText = SelectSearchTextSourceSql;
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    string title = reader.GetString(1);
                    rows.Add((reader.GetInt64(0), title, CreateTitleSortKey(title),
                        string.Join(" ", SeforimDbCatalogTextNormalizer.Tokenize(reader.GetString(2)))));
                }
            }
            rows.Sort(CompareCatalogRows);

            string hash;
            using (var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256))
            {
                foreach (var row in rows)
                    sha.AppendData(Encoding.UTF8.GetBytes(row.Id + "\t" + row.Text + "\n"));   // order is part of it
                hash = Convert.ToHexString(sha.GetHashAndReset());
            }

            using (var check = connection.CreateCommand())
            {
                check.CommandText = SourceHashTableExistsSql;
                if (Convert.ToInt64(check.ExecuteScalar()) == 1)
                {
                    check.CommandText = SelectSourceHashSql;
                    if (check.ExecuteScalar() is string stored && stored == hash)
                    {
                        if (!letterRanksTableExists) BuildLetterRanksTable(connection, rows);
                        return !titleAuthorIndexExists || !letterRanksTableExists;
                    }
                }
            }

            using (var create = connection.CreateCommand())
            {
                create.CommandText = CreateSearchTablesSql;
                create.ExecuteNonQuery();
            }

            using (var transaction = connection.BeginTransaction())
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = InsertSearchRowSql;
                var rank = insert.Parameters.Add("@rank", SqliteType.Integer);
                var id = insert.Parameters.Add("@id", SqliteType.Integer);
                var text = insert.Parameters.Add("@text", SqliteType.Text);
                for (int i = 0; i < rows.Count; i++)
                {
                    rank.Value = i + 1;
                    id.Value = rows[i].Id;
                    text.Value = rows[i].Text;
                    insert.ExecuteNonQuery();
                }
                transaction.Commit();
            }

            using var finish = connection.CreateCommand();
            finish.CommandText = OptimizeSearchTableSql;
            finish.ExecuteNonQuery();
            // After the commit and merge: fts5vocab reads the written index.
            finish.CommandText = FillWordsTableSql;
            finish.ExecuteNonQuery();
            BuildLetterRanksTable(connection, rows);
            // Last: a build that stopped earlier has no hash, so the next run builds again.
            finish.CommandText = StoreSourceHashSql;
            finish.Parameters.AddWithValue("@hash", hash);
            finish.ExecuteNonQuery();
            finish.Parameters.Clear();
            finish.CommandText = "VACUUM";
            finish.ExecuteNonQuery();
            return true;
        }

        private static void BuildLetterRanksTable(SqliteConnection connection,
            List<(long Id, string Title, string SortTitle, string Text)> rows)
        {
            using var transaction = connection.BeginTransaction();
            using var create = connection.CreateCommand();
            create.Transaction = transaction;
            create.CommandText = CreateLetterRanksTableSql;
            create.ExecuteNonQuery();

            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = InsertLetterRankSql;
            var letterParameter = insert.Parameters.Add("@letter", SqliteType.Text);
            var rankParameter = insert.Parameters.Add("@rank", SqliteType.Integer);
            var insertedLetters = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < rows.Count; i++)
            {
                string letter = HebrewCatalogInitial(rows[i].Title);
                if (letter.Length == 0 || !insertedLetters.Add(letter)) continue;
                letterParameter.Value = letter;
                rankParameter.Value = i + 1;
                insert.ExecuteNonQuery();
            }
            transaction.Commit();
        }

        private static void AttachGroupBooks(SqliteConnection connection, List<HebrewBook> books, CancellationToken ct)
        {
            using var lookup = connection.CreateCommand();
            lookup.CommandText = SelectBooksByTitleAuthorSql;
            var titleParameter = lookup.Parameters.Add("@title", SqliteType.Text);
            var issuePatternParameter = lookup.Parameters.Add("@issuePattern", SqliteType.Text);
            var hebrewPartPatternParameter = lookup.Parameters.Add("@hebrewPartPattern", SqliteType.Text);
            var hebrewVolumePatternParameter = lookup.Parameters.Add("@hebrewVolumePattern", SqliteType.Text);
            var englishPartPatternParameter = lookup.Parameters.Add("@englishPartPattern", SqliteType.Text);
            var englishVolumePatternParameter = lookup.Parameters.Add("@englishVolumePattern", SqliteType.Text);
            var englishVolumeWordPatternParameter = lookup.Parameters.Add("@englishVolumeWordPattern", SqliteType.Text);
            var authorParameter = lookup.Parameters.Add("@author", SqliteType.Text);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var book in books)
            {
                string title = book.Title.Trim();
                string author = book.Author.Trim();
                if (title.Length == 0 || author.Length == 0) continue;

                string groupTitle = GroupTitle(title);
                string key = groupTitle.Length.ToString(CultureInfo.InvariantCulture) + ":" + groupTitle
                    + author.Length.ToString(CultureInfo.InvariantCulture) + ":" + author;
                if (!visited.Add(key)) continue;

                string escapedGroupTitle = EscapeLike(groupTitle);
                titleParameter.Value = groupTitle;
                issuePatternParameter.Value = escapedGroupTitle + "%No. %";
                hebrewPartPatternParameter.Value = escapedGroupTitle + "%חלק %";
                hebrewVolumePatternParameter.Value = escapedGroupTitle + "%כרך %";
                englishPartPatternParameter.Value = escapedGroupTitle + "%Part%";
                englishVolumePatternParameter.Value = escapedGroupTitle + "%Vol.%";
                englishVolumeWordPatternParameter.Value = escapedGroupTitle + "%Volume%";
                authorParameter.Value = author;
                var group = new List<HebrewBook>();
                using (var reader = lookup.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        ct.ThrowIfCancellationRequested();
                        group.Add(new HebrewBook
                        {
                            Id = reader.GetInt32(1),
                            Title = reader.IsDBNull(2) ? "" : reader.GetString(2),
                            Author = reader.IsDBNull(3) ? "" : reader.GetString(3),
                            PrintingPlace = reader.IsDBNull(4) ? "" : reader.GetString(4),
                            PrintingYear = reader.IsDBNull(5) ? "" : reader.GetString(5),
                            Pages = reader.IsDBNull(6) ? (int?)null : reader.GetInt32(6),
                            Categories = reader.IsDBNull(7) ? "" : reader.GetString(7),
                        });
                    }
                }

                if (group.Count > 1) book.GroupBooks = group;
            }
        }

        private static string GroupTitle(string title)
        {
            Match suffix = GroupedTitleSuffixRegex.Match(title);
            return suffix.Success
                ? title[..suffix.Index].TrimEnd(' ', '-', '–', '—', ':', ',', '(', '[')
                : title;
        }

        private static readonly Regex GroupedTitleSuffixRegex = new(
            @"(?:\s+|[-–—:,(\[]\s*)(?:No\.?|חלק|כרך|parts?|vol(?:ume)?\.?)\s*"
            + @"(?=(?:\d+(?:[-–]\d+)?|[א-ת]{1,3}[׳״']?|[a-z]{1,2}|"
            + @"ראשון|שני|שלישי|רביעי|חמישי|שישי|שביעי|שמיני|תשיעי|עשירי|"
            + @"one|two|three|four|five|six|seven|eight|nine|ten|"
            + @"first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth|"
            + @"i{1,3}|iv|v|vi{0,3}|ix|x)(?:$|\s|[\p{P}]))"
            + @".*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static string EscapeLike(string value) =>
            value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

        private static readonly CompareInfo HebrewTitleComparer = CultureInfo.GetCultureInfo("he-IL").CompareInfo;
        private static readonly CompareInfo EnglishTitleComparer = CultureInfo.GetCultureInfo("en-US").CompareInfo;
        private const CompareOptions TitleCompareOptions =
            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreSymbols;

        private static int CompareCatalogRows((long Id, string Title, string SortTitle, string Text) left,
            (long Id, string Title, string SortTitle, string Text) right)
        {
            int leftGroup = TitleGroup(left.Title);
            int rightGroup = TitleGroup(right.Title);
            int groupOrder = leftGroup.CompareTo(rightGroup);
            if (groupOrder != 0) return groupOrder;

            CompareInfo comparer = leftGroup == 0 ? HebrewTitleComparer : EnglishTitleComparer;
            int titleOrder = comparer.Compare(left.SortTitle, right.SortTitle, TitleCompareOptions);
            return titleOrder != 0 ? titleOrder : left.Id.CompareTo(right.Id);
        }

        private static string CreateTitleSortKey(string title)
        {
            var key = new StringBuilder(title.Length);
            foreach (char character in title)
                if (char.IsLetter(character)) key.Append(character);
            return key.ToString();
        }

        private static string HebrewCatalogInitial(string title)
        {
            foreach (char character in title)
            {
                if (character >= '\u05D0' && character <= '\u05EA')
                    return NormalizeHebrewCatalogLetter(character);
                if ((character >= 'A' && character <= 'Z') || (character >= 'a' && character <= 'z'))
                    return "";
            }
            return "";
        }

        private static string NormalizeHebrewCatalogLetter(char letter) => letter switch
        {
            '\u05DA' => "\u05DB",
            '\u05DD' => "\u05DE",
            '\u05DF' => "\u05E0",
            '\u05E3' => "\u05E4",
            '\u05E5' => "\u05E6",
            >= '\u05D0' and <= '\u05EA' => letter.ToString(),
            _ => "",
        };

        private static int TitleGroup(string title)
        {
            foreach (char character in title)
            {
                if (!char.IsLetter(character)) continue;
                if (character >= '\u05D0' && character <= '\u05EA') return 0;
                return 1;
            }
            return 1;
        }

        /// <summary>The catalog titles of <paramref name="ids"/> (ids the catalog does not list are left out).</summary>
        public Dictionary<int, string> TitlesOf(IReadOnlyCollection<int> ids)
        {
            var titles = new Dictionary<int, string>();
            if (!IsAvailable || ids.Count == 0) return titles;

            using var connection = SqliteConnectionFactory.OpenCorpusRead(_databasePath);
            using var command = connection.CreateCommand();
            var names = new List<string>(ids.Count);
            int i = 0;
            foreach (int id in ids)
            {
                string name = "@id" + i++;
                names.Add(name);
                command.Parameters.AddWithValue(name, id);
            }
            command.CommandText = "SELECT id, title FROM hebrewBooks WHERE id IN (" + string.Join(",", names) + ")";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                if (!reader.IsDBNull(1)) titles[reader.GetInt32(0)] = reader.GetString(1);
            return titles;
        }
    }
}

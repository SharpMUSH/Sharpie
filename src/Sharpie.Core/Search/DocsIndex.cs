using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Sharpie.Core.Corpus;

namespace Sharpie.Core.Search;

/// <summary>One search result: a section of a page that matched.</summary>
public sealed record SearchHit(string Url, string Title, string Heading, string? HelpTopic, string Snippet);

/// <summary>
/// A full-text index of the public docs in one SQLite file. A build writes a new file beside the old one
/// and moves it into place, so a search never sees half an index.
/// </summary>
public sealed partial class DocsIndex(string path)
{
	public const int MaxPageCharacters = 24_000;
	private const int MaxSectionsPerPage = 2;

	public string Path { get; } = path;

	public bool Exists => File.Exists(Path);

	public static void Build(string path, IEnumerable<DocPage> pages)
	{
		var building = path + ".building";
		File.Delete(building);
		using (var connection = Open(building, SqliteOpenMode.ReadWriteCreate))
		{
			Execute(connection, """
				CREATE TABLE pages(url TEXT PRIMARY KEY, title TEXT NOT NULL, source TEXT NOT NULL, help TEXT);
				CREATE TABLE sections(url TEXT NOT NULL, ordinal INTEGER NOT NULL, heading TEXT NOT NULL, anchor TEXT NOT NULL, text TEXT NOT NULL, help TEXT);
				CREATE VIRTUAL TABLE chunks USING fts5(title, heading, help, body, section UNINDEXED, tokenize = 'porter unicode61');
				""");

			using var transaction = connection.BeginTransaction();
			using var page = Command(connection, "INSERT OR IGNORE INTO pages(url, title, source, help) VALUES ($url, $title, $source, $help)");
			using var section = Command(connection, "INSERT INTO sections(url, ordinal, heading, anchor, text, help) VALUES ($url, $ordinal, $heading, $anchor, $text, $help)");
			using var chunk = Command(connection, "INSERT INTO chunks(title, heading, help, body, section) VALUES ($title, $heading, $help, $body, $section)");
			foreach (var doc in pages)
			{
				Bind(page, ("$url", doc.Url), ("$title", doc.Title), ("$source", doc.Source), ("$help", doc.HelpTopic));
				if (page.ExecuteNonQuery() == 0)
				{
					continue;
				}

				for (var i = 0; i < doc.Sections.Count; i++)
				{
					var s = doc.Sections[i];
					Bind(section, ("$url", doc.Url), ("$ordinal", i), ("$heading", s.Heading), ("$anchor", s.Anchor), ("$text", s.Text), ("$help", s.HelpTopic));
					section.ExecuteNonQuery();
					Bind(chunk, ("$title", doc.Title), ("$heading", s.Heading), ("$help", s.HelpTopic ?? doc.HelpTopic), ("$body", s.Text), ("$section", connection.LastInsertRowId()));
					chunk.ExecuteNonQuery();
				}
			}

			transaction.Commit();
		}

		SqliteConnection.ClearAllPools();
		File.Move(building, path, overwrite: true);
	}

	public int PageCount()
	{
		using var connection = Open(Path, SqliteOpenMode.ReadOnly);
		using var command = Command(connection, "SELECT count(*) FROM pages");
		return Convert.ToInt32(command.ExecuteScalar());
	}

	/// <summary>
	/// Every page as one line (title, address, in-game help topic), grouped by source and sorted, so the same
	/// docs always give the same text. It goes at the front of every request, where the prompt cache keeps it.
	/// </summary>
	public string Map()
	{
		using var connection = Open(Path, SqliteOpenMode.ReadOnly);
		using var command = Command(connection, "SELECT source, title, url, help FROM pages ORDER BY source, url");
		using var reader = command.ExecuteReader();
		var map = new StringBuilder();
		string? source = null;
		while (reader.Read())
		{
			if (reader.GetString(0) != source)
			{
				source = reader.GetString(0);
				map.Append(map.Length == 0 ? "" : "\n").Append("## ").Append(source).Append('\n');
			}

			map.Append("- ").Append(reader.GetString(1)).Append(" | ").Append(reader.GetString(2));
			if (!reader.IsDBNull(3))
			{
				map.Append(" | help ").Append(reader.GetString(3));
			}

			map.Append('\n');
		}

		return map.ToString();
	}

	/// <summary>The best-matching sections for a query, at most two per page.</summary>
	public IReadOnlyList<SearchHit> Search(string query, int limit = 8)
	{
		var match = MatchExpression(query);
		if (match.Length == 0)
		{
			return [];
		}

		using var connection = Open(Path, SqliteOpenMode.ReadOnly);
		using var command = Command(connection, """
			SELECT s.url, p.title, s.heading, s.anchor, coalesce(s.help, p.help), snippet(chunks, 3, '', '', ' … ', 48)
			FROM chunks
			JOIN sections s ON s.rowid = chunks.section
			JOIN pages p ON p.url = s.url
			WHERE chunks MATCH $match
			ORDER BY bm25(chunks, 8.0, 4.0, 8.0, 1.0)
			LIMIT $scan
			""");
		Bind(command, ("$match", match), ("$scan", limit * 4));

		var hits = new List<SearchHit>();
		var perPage = new Dictionary<string, int>();
		using var reader = command.ExecuteReader();
		while (reader.Read() && hits.Count < limit)
		{
			var url = reader.GetString(0);
			perPage[url] = perPage.GetValueOrDefault(url) + 1;
			if (perPage[url] > MaxSectionsPerPage)
			{
				continue;
			}

			var anchor = reader.GetString(3);
			hits.Add(new SearchHit(
				anchor.Length == 0 ? url : $"{url}#{anchor}",
				reader.GetString(1),
				reader.GetString(2),
				reader.IsDBNull(4) ? null : reader.GetString(4),
				reader.GetString(5)));
		}

		return hits;
	}

	/// <summary>
	/// A page as plain text, or null when no page has that address. An address with a <c>#fragment</c> naming
	/// one of the page's sections starts at that section, so a long page's later parts can be read. A page
	/// longer than <paramref name="limit"/> characters is cut at a section with a note.
	/// </summary>
	public string? ReadPage(string url, int limit = MaxPageCharacters)
	{
		var parts = url.Trim().Split('#', 2);
		var bare = parts[0];
		var fragment = parts.Length > 1 ? parts[1] : "";
		using var connection = Open(Path, SqliteOpenMode.ReadOnly);
		using var pageCommand = Command(connection, "SELECT url, title, help FROM pages WHERE url = $url OR url = $slash");
		Bind(pageCommand, ("$url", bare), ("$slash", bare.EndsWith('/') ? bare : bare + "/"));
		using var pageReader = pageCommand.ExecuteReader();
		if (!pageReader.Read())
		{
			return null;
		}

		var pageUrl = pageReader.GetString(0);
		var text = new StringBuilder();
		text.Append("# ").Append(pageReader.GetString(1)).Append('\n');
		text.Append("Address: ").Append(pageUrl).Append('\n');
		if (!pageReader.IsDBNull(2))
		{
			text.Append("In game: help ").Append(pageReader.GetString(2)).Append('\n');
		}

		var sections = new List<(string Heading, string Anchor, string Text, string? Help)>();
		using (var command = Command(connection, "SELECT heading, anchor, text, help FROM sections WHERE url = $url ORDER BY ordinal"))
		{
			Bind(command, ("$url", pageUrl));
			using var reader = command.ExecuteReader();
			while (reader.Read())
			{
				sections.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
			}
		}

		var start = fragment.Length == 0 ? -1 : sections.FindIndex(s => s.Anchor == fragment);
		if (start > 0)
		{
			text.Append("[Starting at this section; read the address without #").Append(fragment).Append(" for the whole page.]\n");
		}

		foreach (var (heading, _, body, help) in sections.Skip(Math.Max(start, 0)))
		{
			if (heading.Length > 0)
			{
				text.Append("\n## ").Append(heading).Append('\n');
				if (help is not null && help != heading)
				{
					text.Append("In game: help ").Append(help).Append('\n');
				}
			}

			text.Append('\n').Append(body).Append('\n');
			if (text.Length > limit)
			{
				text.Length = limit;
				text.Append("\n[The page continues; read it again from a later section's #address, or search for that part.]");
				break;
			}
		}

		return text.ToString();
	}

	/// <summary>
	/// The help entry the game shows for <c>help &lt;topic&gt;</c>, read from its section on, or null when no page
	/// has that topic. Case is ignored, and <c>iter</c> finds <c>iter()</c> as it does in the game.
	/// </summary>
	public string? HelpEntry(string topic, int limit = 6_000)
	{
		topic = topic.Trim().ToLowerInvariant();
		if (topic.Length == 0)
		{
			return null;
		}

		string url;
		using (var connection = Open(Path, SqliteOpenMode.ReadOnly))
		using (var command = Command(connection, """
			SELECT s.url, s.anchor
			FROM sections s
			JOIN pages p ON p.url = s.url
			WHERE lower(coalesce(s.help, p.help)) IN ($topic, $function)
			ORDER BY lower(coalesce(s.help, p.help)) = $topic DESC, s.ordinal
			LIMIT 1
			"""))
		{
			Bind(command, ("$topic", topic), ("$function", topic.EndsWith("()", StringComparison.Ordinal) ? topic : topic + "()"));
			using var reader = command.ExecuteReader();
			if (!reader.Read())
			{
				return null;
			}

			var anchor = reader.GetString(1);
			url = anchor.Length == 0 ? reader.GetString(0) : $"{reader.GetString(0)}#{anchor}";
		}

		return ReadPage(url, limit);
	}

	/// <summary>
	/// Each word of the query as a quoted FTS5 term, joined with OR, so nothing a person types is read as
	/// query syntax.
	/// </summary>
	public static string MatchExpression(string query) =>
		string.Join(" OR ", Word().Matches(query)
			.Select(m => m.Value.ToLowerInvariant())
			.Distinct()
			.Take(24)
			.Select(w => $"\"{w}\""));

	private static SqliteConnection Open(string path, SqliteOpenMode mode)
	{
		var connection = new SqliteConnection(new SqliteConnectionStringBuilder
		{
			DataSource = path,
			Mode = mode,
			Pooling = false,
		}.ToString());
		connection.Open();
		return connection;
	}

	private static void Execute(SqliteConnection connection, string sql)
	{
		using var command = Command(connection, sql);
		command.ExecuteNonQuery();
	}

	private static SqliteCommand Command(SqliteConnection connection, string sql)
	{
		var command = connection.CreateCommand();
		command.CommandText = sql;
		return command;
	}

	private static void Bind(SqliteCommand command, params (string Name, object? Value)[] values)
	{
		command.Parameters.Clear();
		foreach (var (name, value) in values)
		{
			command.Parameters.AddWithValue(name, value ?? DBNull.Value);
		}
	}

	[GeneratedRegex(@"[\p{L}\p{N}_]+")]
	private static partial Regex Word();
}

internal static class SqliteExtensions
{
	public static long LastInsertRowId(this SqliteConnection connection)
	{
		using var command = connection.CreateCommand();
		command.CommandText = "SELECT last_insert_rowid()";
		return (long)command.ExecuteScalar()!;
	}
}

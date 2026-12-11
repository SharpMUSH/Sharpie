using System.Globalization;
using Microsoft.Data.Sqlite;
using Sharpie.Core.Search;

namespace Sharpie.Core.Memory;

/// <summary>An answer a Helper saved for Sharpie to use on later questions.</summary>
public sealed record HelperNote(long Id, DateTimeOffset At, ulong Thread, string Question, string Answer, string Helper);

/// <summary>A search result from the Helper notes.</summary>
public sealed record NoteHit(long Id, string Question, string Snippet);

/// <summary>
/// What Sharpie remembers between posts, kept apart from the docs index and the 30-day log. Helper notes are
/// written only by Helpers and kept until a Helper retires them, once the docs cover them. Member facts are
/// short things a member said about their own game, used only when that member asks, and dropped when they
/// have not been confirmed for <see cref="MemberFactDays"/> days.
/// </summary>
public sealed class SharpieMemory
{
	public const int MemberFactDays = 30;
	public const int MaxFactCharacters = 200;
	public const int MaxFactsPerMember = 10;
	public const string NotePrefix = "note:";

	private readonly string connectionString;
	private readonly TimeProvider time;

	public SharpieMemory(string path, TimeProvider time)
	{
		this.time = time;
		connectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
		Execute("""
			PRAGMA journal_mode = WAL;
			CREATE TABLE IF NOT EXISTS notes(
				id INTEGER PRIMARY KEY, at TEXT NOT NULL, thread INTEGER NOT NULL, question TEXT NOT NULL,
				answer TEXT NOT NULL, helper TEXT NOT NULL, retired_at TEXT);
			CREATE VIRTUAL TABLE IF NOT EXISTS notes_text USING fts5(question, answer, content = 'notes', content_rowid = 'id', tokenize = 'porter unicode61');
			CREATE TRIGGER IF NOT EXISTS notes_added AFTER INSERT ON notes BEGIN
				INSERT INTO notes_text(rowid, question, answer) VALUES (new.id, new.question, new.answer);
			END;
			CREATE TABLE IF NOT EXISTS member_facts(
				member INTEGER NOT NULL, fact TEXT NOT NULL, at TEXT NOT NULL, PRIMARY KEY(member, fact));
			CREATE TABLE IF NOT EXISTS forgotten(member INTEGER PRIMARY KEY, at TEXT NOT NULL);
			CREATE TABLE IF NOT EXISTS settings(name TEXT PRIMARY KEY, value TEXT NOT NULL);
			""");
	}

	public long AddNote(ulong thread, string question, string answer, string helper)
	{
		using var connection = Open();
		using var command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO notes(at, thread, question, answer, helper) VALUES ($at, $thread, $question, $answer, $helper);
			SELECT last_insert_rowid();
			""";
		Bind(command, ("$at", Stamp(time.GetUtcNow())), ("$thread", (long)thread), ("$question", question.Trim()),
			("$answer", answer.Trim()), ("$helper", helper));
		return (long)command.ExecuteScalar()!;
	}

	/// <summary>Takes a note out of use, once the docs say the same. Returns false when no such note is in use.</summary>
	public bool RetireNote(long id) =>
		Execute("UPDATE notes SET retired_at = $at WHERE id = $id AND retired_at IS NULL", ("$at", Stamp(time.GetUtcNow())), ("$id", id)) > 0;

	public HelperNote? Note(long id) =>
		Notes("WHERE id = $id AND retired_at IS NULL", ("$id", id)).FirstOrDefault();

	/// <summary>Every note in use, oldest first: the list of what the docs are missing.</summary>
	public IReadOnlyList<HelperNote> ActiveNotes() => Notes("WHERE retired_at IS NULL ORDER BY id");

	/// <summary>The notes in use that best match a query.</summary>
	public IReadOnlyList<NoteHit> SearchNotes(string query, int limit = 3)
	{
		var match = DocsIndex.MatchExpression(query);
		if (match.Length == 0)
		{
			return [];
		}

		using var connection = Open();
		using var command = connection.CreateCommand();
		command.CommandText = """
			SELECT n.id, n.question, snippet(notes_text, 1, '', '', ' … ', 32)
			FROM notes_text JOIN notes n ON n.id = notes_text.rowid
			WHERE notes_text MATCH $match AND n.retired_at IS NULL
			ORDER BY bm25(notes_text, 4.0, 1.0)
			LIMIT $limit
			""";
		Bind(command, ("$match", match), ("$limit", limit));
		using var reader = command.ExecuteReader();
		var hits = new List<NoteHit>();
		while (reader.Read())
		{
			hits.Add(new NoteHit(reader.GetInt64(0), reader.GetString(1), reader.GetString(2)));
		}

		return hits;
	}

	/// <summary>
	/// Remembers something a member said about their own game, or confirms it again. A member keeps at most
	/// <see cref="MaxFactsPerMember"/> facts; the oldest goes first. <paramref name="heardAt"/> is when the
	/// member asked the question that taught it: a fact asked before the member last used /forget-me is not kept.
	/// The check and the write are one statement, so a /forget-me cannot land between them.
	/// </summary>
	public void RememberFact(ulong member, string fact, DateTimeOffset heardAt)
	{
		fact = fact.ReplaceLineEndings(" ").Trim();
		if (fact.Length is 0 or > MaxFactCharacters)
		{
			return;
		}

		Execute("""
			INSERT OR REPLACE INTO member_facts(member, fact, at)
			SELECT $member, $fact, $at
			WHERE NOT EXISTS (SELECT 1 FROM forgotten WHERE member = $member AND at >= $heard)
			""", ("$member", (long)member), ("$fact", fact), ("$at", Stamp(time.GetUtcNow())), ("$heard", Stamp(heardAt)));
		Execute("""
			DELETE FROM member_facts WHERE member = $member AND rowid NOT IN (
				SELECT rowid FROM member_facts WHERE member = $member ORDER BY at DESC, rowid DESC LIMIT $keep)
			""", ("$member", (long)member), ("$keep", MaxFactsPerMember));
	}

	/// <summary>A member's facts from the last <see cref="MemberFactDays"/> days, oldest first.</summary>
	public IReadOnlyList<string> FactsAbout(ulong member)
	{
		using var connection = Open();
		using var command = connection.CreateCommand();
		command.CommandText = "SELECT fact FROM member_facts WHERE member = $member AND at >= $since ORDER BY at";
		Bind(command, ("$member", (long)member), ("$since", Stamp(time.GetUtcNow() - TimeSpan.FromDays(MemberFactDays))));
		using var reader = command.ExecuteReader();
		var facts = new List<string>();
		while (reader.Read())
		{
			facts.Add(reader.GetString(0));
		}

		return facts;
	}

	/// <summary>Forgets everything about a member. Returns how many facts went.</summary>
	public int ForgetMember(ulong member)
	{
		Execute("INSERT OR REPLACE INTO forgotten(member, at) VALUES ($member, $at)",
			("$member", (long)member), ("$at", Stamp(time.GetUtcNow())));
		return Execute("DELETE FROM member_facts WHERE member = $member", ("$member", (long)member));
	}

	/// <summary>
	/// Drops member facts older than <see cref="MemberFactDays"/> days. A /forget-me time stays: an old post can
	/// still be read, and nothing in it may be learned again.
	/// </summary>
	public void Purge() =>
		Execute("DELETE FROM member_facts WHERE at < $before", ("$before", Stamp(time.GetUtcNow() - TimeSpan.FromDays(MemberFactDays))));

	/// <summary>When the list of notes was last posted for the Helpers, or null if never.</summary>
	public DateTimeOffset? NotesListedAt
	{
		get
		{
			using var connection = Open();
			using var command = connection.CreateCommand();
			command.CommandText = "SELECT value FROM settings WHERE name = 'notes_listed_at'";
			return command.ExecuteScalar() is string value ? DateTimeOffset.Parse(value, CultureInfo.InvariantCulture) : null;
		}
		set => Execute("INSERT OR REPLACE INTO settings(name, value) VALUES ('notes_listed_at', $value)", ("$value", Stamp(value ?? time.GetUtcNow())));
	}

	/// <summary>
	/// The publication time of the last SharpMUSH release Sharpie announced, or null before the first look. Releases
	/// published after it are announced.
	/// </summary>
	public DateTimeOffset? ReleasesAnnouncedThrough
	{
		get
		{
			using var connection = Open();
			using var command = connection.CreateCommand();
			command.CommandText = "SELECT value FROM settings WHERE name = 'releases_announced_through'";
			return command.ExecuteScalar() is string value ? DateTimeOffset.Parse(value, CultureInfo.InvariantCulture) : null;
		}
		set => Execute("INSERT OR REPLACE INTO settings(name, value) VALUES ('releases_announced_through', $value)", ("$value", Stamp(value ?? time.GetUtcNow())));
	}

	/// <summary>
	/// The notes in use, oldest first, each with the post it came from: what the docs are missing.
	/// <paramref name="command"/> is the slash command that retires one.
	/// </summary>
	public static string List(IReadOnlyList<HelperNote> notes, string command)
	{
		if (notes.Count == 0)
		{
			return "There are no Helper notes in use.";
		}

		var text = new System.Text.StringBuilder($"Helper notes Sharpie answers from, to fold into the docs. Retire one with `{command} retire:<number>` once the docs cover it.\n");
		foreach (var note in notes)
		{
			var question = note.Question.Split('\n', 2)[0];
			question = question.Length <= 120 ? question : question[..119] + "…";
			text.Append(CultureInfo.InvariantCulture, $"\n**{note.Id}** · {note.At:yyyy-MM-dd} · {note.Helper} · <#{note.Thread}>\n{question}\n");
		}

		return text.ToString();
	}

	private IReadOnlyList<HelperNote> Notes(string where, params (string Name, object? Value)[] values)
	{
		using var connection = Open();
		using var command = connection.CreateCommand();
		command.CommandText = "SELECT id, at, thread, question, answer, helper FROM notes " + where;
		Bind(command, values);
		using var reader = command.ExecuteReader();
		var notes = new List<HelperNote>();
		while (reader.Read())
		{
			notes.Add(new HelperNote(reader.GetInt64(0), DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
				(ulong)reader.GetInt64(2), reader.GetString(3), reader.GetString(4), reader.GetString(5)));
		}

		return notes;
	}

	private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

	private SqliteConnection Open()
	{
		var connection = new SqliteConnection(connectionString);
		connection.Open();
		return connection;
	}

	private int Execute(string sql, params (string Name, object? Value)[] values)
	{
		using var connection = Open();
		using var command = connection.CreateCommand();
		command.CommandText = sql;
		Bind(command, values);
		return command.ExecuteNonQuery();
	}

	private static void Bind(SqliteCommand command, params (string Name, object? Value)[] values)
	{
		foreach (var (name, value) in values)
		{
			command.Parameters.AddWithValue(name, value ?? DBNull.Value);
		}
	}
}

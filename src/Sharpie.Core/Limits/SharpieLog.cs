using Microsoft.Data.Sqlite;

namespace Sharpie.Core.Limits;

/// <summary>One answered question, for the weekly review.</summary>
public sealed record LoggedAnswer(
	long Id, DateTimeOffset At, ulong Thread, ulong Message, string Asker, string Question, string Answer,
	string? HandOverReason, decimal CostUsd, string? Verdict);

/// <summary>Spend limits, in US dollars at list price.</summary>
public sealed record SpendLimits(decimal Monthly = 150m, decimal Daily = 15m);

/// <summary>
/// What Sharpie keeps: the questions and answers posted in the public help forum, and what each cost. Rows
/// older than the retention period are removed.
/// </summary>
public sealed class SharpieLog
{
	private readonly string connectionString;
	private readonly TimeProvider time;

	public SharpieLog(string path, TimeProvider time)
	{
		this.time = time;
		connectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
		using var connection = Open();
		using var command = connection.CreateCommand();
		command.CommandText = """
			PRAGMA journal_mode = WAL;
			CREATE TABLE IF NOT EXISTS answers(
				id INTEGER PRIMARY KEY, at TEXT NOT NULL, thread INTEGER NOT NULL, message INTEGER NOT NULL,
				asker TEXT NOT NULL, question TEXT NOT NULL, answer TEXT NOT NULL, hand_over TEXT,
				cost TEXT NOT NULL, verdict TEXT);
			CREATE INDEX IF NOT EXISTS answers_at ON answers(at);
			CREATE INDEX IF NOT EXISTS answers_message ON answers(message);
			CREATE TABLE IF NOT EXISTS spend(at TEXT NOT NULL, cost TEXT NOT NULL);
			CREATE TABLE IF NOT EXISTS askers(thread INTEGER PRIMARY KEY, member INTEGER NOT NULL);
			CREATE TABLE IF NOT EXISTS handed_over(thread INTEGER PRIMARY KEY, at TEXT NOT NULL);
			CREATE INDEX IF NOT EXISTS spend_at ON spend(at);
			""";
		command.ExecuteNonQuery();
	}

	/// <summary>Records what a model call cost, whether or not an answer came of it.</summary>
	public void RecordSpend(decimal cost) =>
		Execute("INSERT INTO spend(at, cost) VALUES ($at, $cost)", ("$at", Stamp(time.GetUtcNow())), ("$cost", cost.ToString(System.Globalization.CultureInfo.InvariantCulture)));

	public long RecordAnswer(ulong thread, ulong message, string asker, string question, string answer, string? handOver, decimal cost)
	{
		using var connection = Open();
		using var command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO answers(at, thread, message, asker, question, answer, hand_over, cost)
			VALUES ($at, $thread, $message, $asker, $question, $answer, $handOver, $cost);
			SELECT last_insert_rowid();
			""";
		Bind(command, ("$at", Stamp(time.GetUtcNow())), ("$thread", (long)thread), ("$message", (long)message), ("$asker", asker),
			("$question", question), ("$answer", answer), ("$handOver", handOver),
			("$cost", cost.ToString(System.Globalization.CultureInfo.InvariantCulture)));
		return (long)command.ExecuteScalar()!;
	}

	/// <summary>Remembers who asked in a post Sharpie opened for them with /ask or a mention.</summary>
	public void RecordAsker(ulong thread, ulong member) =>
		Execute("INSERT OR REPLACE INTO askers(thread, member) VALUES ($thread, $member)", ("$thread", (long)thread), ("$member", (long)member));

	public ulong? AskerOf(ulong thread)
	{
		using var connection = Open();
		using var command = connection.CreateCommand();
		command.CommandText = "SELECT member FROM askers WHERE thread = $thread";
		Bind(command, ("$thread", (long)thread));
		return command.ExecuteScalar() is long member ? (ulong)member : null;
	}

	/// <summary>Marks the answer posted as a message: <c>solved</c> or <c>wrong</c>.</summary>
	/// <summary>Records that a post went to a person, whether or not its tag could be set.</summary>
	public void RecordHandOver(ulong thread) =>
		Execute("INSERT OR REPLACE INTO handed_over(thread, at) VALUES ($thread, $at)", ("$thread", (long)thread), ("$at", Stamp(time.GetUtcNow())));

	public bool WasHandedOver(ulong thread)
	{
		using var connection = Open();
		using var command = connection.CreateCommand();
		command.CommandText = "SELECT 1 FROM handed_over WHERE thread = $thread";
		Bind(command, ("$thread", (long)thread));
		return command.ExecuteScalar() is not null;
	}

	public void SetVerdict(ulong message, string verdict) =>
		Execute("UPDATE answers SET verdict = $verdict WHERE message = $message", ("$verdict", verdict), ("$message", (long)message));

	public decimal SpentSince(DateTimeOffset since)
	{
		using var connection = Open();
		using var command = connection.CreateCommand();
		command.CommandText = "SELECT cost FROM spend WHERE at >= $since";
		Bind(command, ("$since", Stamp(since)));
		using var reader = command.ExecuteReader();
		var total = 0m;
		while (reader.Read())
		{
			total += decimal.Parse(reader.GetString(0), System.Globalization.CultureInfo.InvariantCulture);
		}

		return total;
	}

	/// <summary>
	/// Everything spent since a date (answers, hand-overs, keeping the cache warm) divided by the questions
	/// answered or handed over in that time; null with fewer than <paramref name="minimum"/> of them.
	/// </summary>
	public decimal? CostPerQuestionSince(DateTimeOffset since, int minimum)
	{
		using var connection = Open();
		using var command = connection.CreateCommand();
		command.CommandText = "SELECT count(*) FROM answers WHERE at >= $since";
		Bind(command, ("$since", Stamp(since)));
		var questions = Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
		return questions < Math.Max(1, minimum) ? null : SpentSince(since) / questions;
	}

	/// <summary>Whether a new question would go over either limit. Months and days are UTC.</summary>
	public bool OverLimit(SpendLimits limits)
	{
		var now = time.GetUtcNow();
		var month = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
		var day = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero);
		return SpentSince(month) >= limits.Monthly || SpentSince(day) >= limits.Daily;
	}

	/// <summary>Answers marked wrong or handed over since a date, for the weekly review.</summary>
	public IReadOnlyList<LoggedAnswer> NeedingReview(DateTimeOffset since)
	{
		using var connection = Open();
		using var command = connection.CreateCommand();
		command.CommandText = """
			SELECT id, at, thread, message, asker, question, answer, hand_over, cost, verdict FROM answers
			WHERE at >= $since AND (verdict = 'wrong' OR hand_over IS NOT NULL) ORDER BY at
			""";
		Bind(command, ("$since", Stamp(since)));
		using var reader = command.ExecuteReader();
		var rows = new List<LoggedAnswer>();
		while (reader.Read())
		{
			rows.Add(new LoggedAnswer(
				reader.GetInt64(0), DateTimeOffset.Parse(reader.GetString(1), System.Globalization.CultureInfo.InvariantCulture),
				(ulong)reader.GetInt64(2), (ulong)reader.GetInt64(3), reader.GetString(4), reader.GetString(5), reader.GetString(6),
				reader.IsDBNull(7) ? null : reader.GetString(7),
				decimal.Parse(reader.GetString(8), System.Globalization.CultureInfo.InvariantCulture),
				reader.IsDBNull(9) ? null : reader.GetString(9)));
		}

		return rows;
	}

	/// <summary>Removes questions and answers older than the retention period. Spend rows are kept for a year.</summary>
	public void Purge(TimeSpan retention)
	{
		var now = time.GetUtcNow();
		Execute("DELETE FROM answers WHERE at < $before", ("$before", Stamp(now - retention)));
		Execute("DELETE FROM spend WHERE at < $before", ("$before", Stamp(now - TimeSpan.FromDays(366))));
	}

	private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);

	private SqliteConnection Open()
	{
		var connection = new SqliteConnection(connectionString);
		connection.Open();
		return connection;
	}

	private void Execute(string sql, params (string Name, object? Value)[] values)
	{
		using var connection = Open();
		using var command = connection.CreateCommand();
		command.CommandText = sql;
		Bind(command, values);
		command.ExecuteNonQuery();
	}

	private static void Bind(SqliteCommand command, params (string Name, object? Value)[] values)
	{
		foreach (var (name, value) in values)
		{
			command.Parameters.AddWithValue(name, value ?? DBNull.Value);
		}
	}
}

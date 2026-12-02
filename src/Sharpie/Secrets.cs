namespace Sharpie;

/// <summary>
/// Reads a secret from an environment variable, else from a file of the same name in lower case under
/// <c>/run/secrets</c>, where Docker Compose mounts its secrets.
/// </summary>
public static class Secrets
{
	public static string Required(string name)
	{
		var value = Environment.GetEnvironmentVariable(name);
		if (string.IsNullOrWhiteSpace(value))
		{
			var file = Path.Combine(Environment.GetEnvironmentVariable("SHARPIE_SECRETS_PATH") ?? "/run/secrets", name.ToLowerInvariant());
			value = File.Exists(file) ? File.ReadAllText(file) : null;
		}

		return string.IsNullOrWhiteSpace(value)
			? throw new InvalidOperationException($"Set {name}, or put it in /run/secrets/{name.ToLowerInvariant()}.")
			: value.Trim();
	}
}

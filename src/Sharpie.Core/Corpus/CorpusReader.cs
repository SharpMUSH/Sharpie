namespace Sharpie.Core.Corpus;

/// <summary>Reads every page a source includes from a checkout of its repository.</summary>
public static class CorpusReader
{
	public static IEnumerable<DocPage> Read(CorpusSource source, string checkout)
	{
		var root = Path.Combine(checkout, source.Root);
		if (!Directory.Exists(root))
		{
			yield break;
		}

		foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
		{
			var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
			if (relative.Split('/').Any(part => part.StartsWith('.')) || !source.Includes(relative))
			{
				continue;
			}

			var fallbackTitle = Path.GetFileNameWithoutExtension(relative);
			if (fallbackTitle is "README" or "SKILL" or "index")
			{
				var parentName = Path.GetFileName(Path.GetDirectoryName(relative));
				fallbackTitle = string.IsNullOrEmpty(parentName) ? fallbackTitle : parentName;
			}

			var page = MarkdownPage.Parse(source.UrlFor(relative), source.Name, fallbackTitle, File.ReadAllText(file),
				source.IsHelpTopic?.Invoke(relative) ?? false, source.NestsSubheadings?.Invoke(relative) ?? false);
			if (page.Sections.Count > 0)
			{
				yield return page;
			}
		}
	}
}

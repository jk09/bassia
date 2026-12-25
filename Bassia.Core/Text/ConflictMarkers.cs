namespace Bassia.Core.Text;

using System.Text;
using Bassia.Core.Contracts;

/// <summary>The conflict markers of Bassia, as git writes them with a base (diff3 style).</summary>
public sealed class ConflictMarkerRules : IConflictMarkers
{
	private static readonly string[] Markers = ["<<<<<<< ", "||||||| ", ">>>>>>> "];

	public string Materialize(string? baseText, IReadOnlyList<ConflictSide> sides)
	{
		var text = new StringBuilder();
		text.Append("<<<<<<< ").Append(sides[0].Label).Append('\n').Append(Body(sides[0].Text));
		text.Append("||||||| base\n").Append(Body(baseText));
		for (var index = 1; index < sides.Count; index++)
		{
			text.Append("=======\n").Append(Body(sides[index].Text));
		}

		text.Append(">>>>>>> ").Append(sides[^1].Label).Append('\n');
		return text.ToString();
	}

	public bool HasMarkers(string text)
	{
		for (var start = 0; start >= 0 && start < text.Length;)
		{
			var line = text.AsSpan(start);
			foreach (var marker in Markers)
			{
				if (line.StartsWith(marker, StringComparison.Ordinal))
				{
					return true;
				}
			}

			var end = text.IndexOf('\n', start);
			start = end < 0 ? -1 : end + 1;
		}

		return false;
	}

	private static string Body(string? text) =>
		text is null ? "" : text.EndsWith('\n') || text.Length == 0 ? text : text + "\n";
}

/// <summary>The rules of conflict markers, behind a contract-checking proxy when checking is on.</summary>
public static class ConflictMarkers
{
	public static IConflictMarkers Rules { get; } = ContractChecks.Wrap<IConflictMarkers>(new ConflictMarkerRules());

	public static string Materialize(string? baseText, IReadOnlyList<ConflictSide> sides) => Rules.Materialize(baseText, sides);

	public static bool HasMarkers(string text) => Rules.HasMarkers(text);

	/// <summary>Whether a file's content is text that still holds conflict markers.</summary>
	public static bool HasMarkers(byte[] content) => LineDiff.IsText(content) && HasMarkers(Encoding.UTF8.GetString(content));
}

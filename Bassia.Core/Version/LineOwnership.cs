namespace Bassia.Core.Version;

using Bassia.Core.Contracts;

/// <summary>The implementation of <see cref="ILineOwnership"/>; callers use the <see cref="LineOwnership"/> facade.</summary>
public sealed class LineOwnershipRules : ILineOwnership
{
	public IReadOnlyList<OwnedPath> Owned(IReadOnlyList<OpenLine> lines, IReadOnlyCollection<string> paths)
	{
		ArgumentNullException.ThrowIfNull(lines);
		ArgumentNullException.ThrowIfNull(paths);
		var owned = new List<OwnedPath>();
		if (lines.Count == 0)
		{
			return owned;
		}

		foreach (var path in paths)
		{
			if (lines.FirstOrDefault(line => line.Subtree.Owns(path)) is { } owner)
			{
				owned.Add(new OwnedPath(path, owner));
			}
		}

		return owned;
	}
}

/// <summary>What open lines own. Landing on mainline refuses these paths from anyone else, and an import asks before its first landing.</summary>
public static class LineOwnership
{
	public static ILineOwnership Rules { get; } = ContractChecks.Wrap<ILineOwnership>(new LineOwnershipRules());
}

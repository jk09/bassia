namespace Bassia.Cli;

/// <summary>
/// What happened during a command that its user should know although it did not fail, from wherever it was noticed: the
/// command's result lists it under <c>warnings</c>. Each command line collects its own.
/// </summary>
internal static class ResultWarnings
{
	private static readonly AsyncLocal<List<string>?> Collected = new();

	/// <summary>Starts collecting for the command line that runs from here on.</summary>
	public static void Begin() => Collected.Value = [];

	public static void Add(string warning)
	{
		if (Collected.Value is { } warnings)
		{
			lock (warnings)
			{
				if (!warnings.Contains(warning))
				{
					warnings.Add(warning);
				}
			}
		}
	}

	public static IReadOnlyList<string> All
	{
		get
		{
			if (Collected.Value is not { } warnings)
			{
				return [];
			}

			lock (warnings)
			{
				return warnings.ToList();
			}
		}
	}
}

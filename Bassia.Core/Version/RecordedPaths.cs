namespace Bassia.Core.Version;

using Bassia.Core.Contracts;
using Bassia.Core.Model;
using Bassia.Core.Workspaces;

/// <summary>The recorded paths under a policy's ignore rules.</summary>
public sealed class RecordedPaths(RepoPolicy policy) : IRecordedPaths
{
	public static IRecordedPaths Of(RepoPolicy policy) => ContractChecks.Wrap<IRecordedPaths>(new RecordedPaths(policy));

	public bool IsRecorded(string path)
	{
		ArgumentNullException.ThrowIfNull(path);
		path = PathNames.Normalize(path);
		return path.Length > 0 && !path.Equals(CheckoutProvider.MarkerName, StringComparison.OrdinalIgnoreCase) && !policy.IsIgnored(path) && IsRecordedInto(PathNames.Parent(path));
	}

	public bool IsRecordedInto(string folder)
	{
		ArgumentNullException.ThrowIfNull(folder);
		for (folder = PathNames.Normalize(folder); folder.Length > 0; folder = PathNames.Parent(folder))
		{
			if (policy.IsIgnored(folder, true) || PathNames.Name(folder).Equals(".git", StringComparison.OrdinalIgnoreCase) || PathNames.Name(folder).Equals(".bassia", StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}
		}

		return true;
	}
}

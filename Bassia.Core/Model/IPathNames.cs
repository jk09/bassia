#define CONTRACTS_FULL
namespace Bassia.Core.Model;

using System.Diagnostics.Contracts;

/// <summary>
/// The rules of repository paths (<see cref="PathNames"/>): forward-slash separated, relative to the root, without a
/// leading or trailing slash; the root is the empty string. Contracts <c>PN-*</c> in <see cref="PathNamesContracts"/>
/// (catalog: <c>docs/contracts.md</c>).
/// </summary>
[ContractClass(typeof(PathNamesContracts))]
public interface IPathNames
{
	/// <summary>Whether <paramref name="name"/> can be one name of a path: not empty, not "." or "..", no slash, backslash or NUL.</summary>
	[Pure]
	bool IsValidName(string name);

	/// <summary>A user-supplied path made canonical: backslashes become slashes, surrounding slashes and "./" go.</summary>
	[Pure]
	string Normalize(string path);

	/// <summary>The names of a canonical path; none for the root.</summary>
	[Pure]
	string[] Split(string path);

	/// <summary>The path of <paramref name="name"/> in the directory <paramref name="parent"/>.</summary>
	[Pure]
	string Join(string parent, string name);

	/// <summary>The directory holding <paramref name="path"/>; the root for a top-level path.</summary>
	[Pure]
	string Parent(string path);

	/// <summary>The last name of <paramref name="path"/>.</summary>
	[Pure]
	string Name(string path);

	/// <summary>Whether <paramref name="path"/> is <paramref name="prefix"/> itself or inside it. The root contains everything.</summary>
	[Pure]
	bool IsUnder(string path, string prefix);

	/// <summary>Whether two prefixes overlap: one contains the other.</summary>
	[Pure]
	bool Overlap(string a, string b);

	/// <summary>A prefix in its canonical form for leases and policies: normalized, ending with "/" unless it is the root.</summary>
	[Pure]
	string Prefix(string prefix);

	/// <summary>The ancestors of a prefix, root first, excluding the prefix itself ("a/b/" gives "", "a/").</summary>
	[Pure]
	IEnumerable<string> Ancestors(string prefix);
}

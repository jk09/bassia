#define CONTRACTS_FULL
namespace Bassia.Core.Model;

using System.Diagnostics.Contracts;

/// <summary>
/// Content-defined chunking (<see cref="Chunker"/>, FastCDC): cut points depend only on content and fall between the
/// parameters' smallest and largest chunk. Contracts <c>CH-*</c> in <see cref="ChunkerContracts"/> (catalog:
/// <c>docs/contracts.md</c>). The span overload of <see cref="Chunker.Cut(ReadOnlySpan{byte})"/> is not here: a
/// checking proxy cannot pass a <c>ref struct</c>.
/// </summary>
[ContractClass(typeof(ChunkerContracts))]
public interface IChunker
{
	/// <summary>The smallest, average and largest chunk.</summary>
	ChunkParameters Parameters { get; }

	/// <summary>The length of the chunk that starts at the beginning of <paramref name="data"/>.</summary>
	[Pure]
	int Cut(ReadOnlyMemory<byte> data);

	/// <summary>Every chunk of a whole buffer, as (offset, length).</summary>
	[Pure]
	IEnumerable<(int Offset, int Length)> Split(ReadOnlyMemory<byte> data);

	/// <summary>Chunks a stream, calling <paramref name="onChunk"/> with each chunk's bytes.</summary>
	Task SplitAsync(Stream stream, Func<ReadOnlyMemory<byte>, Task> onChunk, CancellationToken ct = default);
}

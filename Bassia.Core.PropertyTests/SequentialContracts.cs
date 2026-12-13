namespace Bassia.Core.PropertyTests;

using System.Runtime.CompilerServices;
using Bassia.Core.Contracts;

/// <summary>Property tests call one store from one thread at a time, so the sequential clauses hold and are checked.</summary>
internal static class SequentialContracts
{
	[ModuleInitializer]
	internal static void TurnOn() => ContractChecks.Sequential = true;
}

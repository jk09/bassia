namespace Bassia.Tests;

using Bassia.Cli;
using Bassia.Core.Version;

/// <summary>What bassia says to someone who mistyped or missed something: suggestions, titles, undo names, agents that are not there.</summary>
public sealed class GuidanceTests
{
	[Theory]
	[InlineData("wrkspace", "'bassia workspace'")]
	[InlineData("land", "'bassia workspace land'")]
	[InlineData("mainlien", "'bassia mainline'")]
	public void AMistypedCommand_IsAnsweredWithTheClosestOnes(string typed, string expected) =>
		Assert.Contains(expected, Suggestions.ForCommand(typed));

	[Fact]
	public void SubcommandsAndSwitches_AreSuggestedToo_AndNothingWhenNothingIsClose()
	{
		var workspace = CommandTable.Find("workspace")!;
		Assert.Contains("'bassia workspace list'", Suggestions.ForSubcommand(workspace, "lst"));
		Assert.Contains("-intent", Suggestions.ForSwitch(workspace.FindChild("create")!, "-intnet"));
		Assert.Equal("", Suggestions.ForCommand("xylophone"));
	}

	[Theory]
	[InlineData("snapshot", "undo snapshot")]
	[InlineData("undo snapshot", "redo snapshot")]
	[InlineData("redo snapshot", "undo snapshot")]
	public void UndoingAnUndo_IsARedo(string operation, string undone) => Assert.Equal(undone, WorkspaceService.UndoOf(operation));

	[Fact]
	public void AnAgentThatIsNotInstalled_IsNamed_ButShellSyntaxIsLeftToTheShell()
	{
		Assert.Equal("no-such-agent-7f3a", ShellCommand.MissingProgram("no-such-agent-7f3a -p"));
		Assert.Null(ShellCommand.MissingProgram("echo hello"));
		Assert.Null(ShellCommand.MissingProgram("agents/run -p"));
		var here = Environment.ProcessPath!;
		var data = typeof(GuidanceTests).Assembly.Location + ".notes.txt";
		File.WriteAllText(data, "not a program");
		Assert.Equal(OperatingSystem.IsWindows() ? null : data, ShellCommand.MissingProgram($"\"{data}\" -p"));
		var gone = Path.Combine(Path.GetDirectoryName(here)!, "no such agent");
		Assert.Null(ShellCommand.MissingProgram($"\"{here}\" -p"));
		Assert.Equal(gone, ShellCommand.MissingProgram($"\"{gone}\" -p"));
		Assert.Null(ShellCommand.MissingProgram("MODEL=x agent"));
	}
}

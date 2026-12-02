using AwesomeAssertions;
using Nullean.Silk.Cli;

namespace Nullean.Silk.Tests;

public class ScaffoldTests
{
	[Test]
	public void The_command_is_called_silk() => SilkInfo.CommandName.Should().Be("silk");

	[Test]
	public void Version_prints_the_command_name_and_exits_zero()
	{
		var writer = new StringWriter();

		SilkCommands.Version(writer).Should().Be(0);

		writer.ToString().Should().StartWith("silk ");
	}
}

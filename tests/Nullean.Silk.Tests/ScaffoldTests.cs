using AwesomeAssertions;

namespace Nullean.Silk.Tests;

public class ScaffoldTests
{
	[Test]
	public void The_command_is_called_silk() => SilkInfo.CommandName.Should().Be("silk");
}

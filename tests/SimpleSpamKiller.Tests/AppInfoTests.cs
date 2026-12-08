using System.Xml.Linq;
using SimpleSpamKiller.Core;

namespace SimpleSpamKiller.Tests;

public class AppInfoTests
{
    [Fact]
    public void VersionComesFromDirectoryBuildProps()
    {
        var props = XDocument.Load(RepoFiles.Find("Directory.Build.props"));
        var expected = props.Descendants("Version").Single().Value;

        Assert.Equal(expected, AppInfo.Version);
    }
}

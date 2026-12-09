using enviro.Forms;
using Xunit;

namespace enviro.Tests.Forms;

/// <summary>
/// Covers the state a freshly opened update window starts in: a package staged by an
/// earlier session must open as Staged (Restart now + Discard download), not Ready.
/// </summary>
public class UpdateFormStateTests
{
    [Fact]
    public void Staged_package_from_an_earlier_session_opens_as_Staged()
    {
        var bed = new UpdateTestBed();
        bed.Feed.StagedHandle = new FakeUpdateHandle("1.1.2");

        Assert.Equal(UpdateViewState.Staged, UpdateFormState.Initial(bed.Installer));
    }

    [Fact]
    public void No_staged_package_opens_as_Ready()
    {
        var bed = new UpdateTestBed();

        Assert.Equal(UpdateViewState.Ready, UpdateFormState.Initial(bed.Installer));
    }

    [Fact]
    public void Elevated_process_opens_as_InfoElevated()
    {
        var bed = new UpdateTestBed(admin: true);
        bed.Feed.StagedHandle = new FakeUpdateHandle("1.1.2");

        Assert.Equal(UpdateViewState.InfoElevated, UpdateFormState.Initial(bed.Installer));
    }

    [Fact]
    public void Portable_layout_opens_as_InfoPortable()
    {
        var bed = new UpdateTestBed(installed: false);

        Assert.Equal(UpdateViewState.InfoPortable, UpdateFormState.Initial(bed.Installer));
    }
}

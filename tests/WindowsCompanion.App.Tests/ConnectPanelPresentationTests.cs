using WindowsCompanion_App.Services;

namespace WindowsCompanion.App.Tests;

public class ConnectPanelPresentationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Without_a_saved_registration_the_panel_offers_a_plain_sign_in(string? url)
    {
        var presentation = ConnectPanelPresentation.Create(url);

        Assert.Equal("Sign in", presentation.SignInLabel);
        Assert.Null(presentation.Notice);
        Assert.Null(presentation.PrefillUrl);
    }

    [Fact]
    public void A_saved_registration_offers_sign_in_again_with_the_server_filled_in()
    {
        var presentation = ConnectPanelPresentation.Create("https://ha.example/");

        Assert.Equal("Sign in again", presentation.SignInLabel);
        Assert.Equal(ConnectPanelPresentation.SignInAgainNotice, presentation.Notice);
        Assert.Contains("will be kept", presentation.Notice);
        Assert.Equal("https://ha.example", presentation.PrefillUrl);
    }
}

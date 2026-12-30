using WindowsCompanion.UI.Tests.Fixtures;
using WindowsCompanion.UI.Tests.Pages;

namespace WindowsCompanion.UI.Tests;

[Collection(UiTestCollection.Name)]
public sealed class SensorFilterUiTests
{
    [UiFact]
    public Task Filter_narrows_list_and_clear_restores_all() =>
        UiScenarioFixture.RunAsync(
            "ui-sensor-filter",
            "filter sensors by name, clear restores all",
            async fixture =>
            {
                new ConnectPage(fixture.Window).EnterUrl(fixture.Scenario.BaseUrl!.AbsoluteUri);
                var status = new StatusPage(fixture.Window);
                status.WaitForConnection("Connected");
                await fixture.Scenario.Interactions.WaitForAsync(
                    interaction => interaction.PathOrMessageType == "update_sensor_states",
                    TimeSpan.FromSeconds(20));

                status.OpenSensors();
                var sensors = new SensorsPage(fixture.Window);
                sensors.WaitUntilVisible();

                // Battery sensor should be visible initially
                Assert.True(sensors.IsSensorVisible("battery_level"));

                // Each step waits for a matching and a non-matching sensor, so it only
                // passes once the filter has applied to the list.
                sensors.SetFilter("BATTERY");
                AutomationWait.Until(
                    () => sensors.IsSensorListed("battery_level")
                          && !sensors.IsSensorListed("display_identity"),
                    "The battery filter should keep Battery Level and hide Display Identity.",
                    sensors.DescribeFilterState);

                sensors.SetFilter("MONITOR");
                AutomationWait.Until(
                    () => sensors.IsSensorListed("display_identity")
                          && !sensors.IsSensorListed("battery_level")
                          && !sensors.IsSensorListed("displays_count"),
                    "Display Identity should match its monitor alias.",
                    sensors.DescribeFilterState);
                Assert.Equal("Display Identity enabled", sensors.SensorName("display_identity"));

                sensors.SetFilter("display");
                AutomationWait.Until(
                    () => sensors.IsSensorListed("display_identity")
                          && sensors.IsSensorListed("displays_count")
                          && !sensors.IsSensorListed("battery_level"),
                    "Display Identity should match the canonical display term.",
                    sensors.DescribeFilterState);

                // Filter with non-matching term shows empty state
                sensors.SetFilter("zzz_no_match_zzz");
                AutomationWait.Until(
                    () => sensors.IsEmptyStateVisible()
                          && !sensors.IsSensorListed("battery_level")
                          && !sensors.IsSensorListed("display_identity"),
                    "Empty state should be visible when no sensors match.",
                    sensors.DescribeFilterState);

                // Clear restores all
                sensors.ClearFilter();
                AutomationWait.Until(
                    () => !sensors.IsEmptyStateVisible()
                          && sensors.IsSensorListed("battery_level")
                          && sensors.IsSensorListed("display_identity")
                          && sensors.IsSensorListed("displays_count"),
                    "All sensors should reappear after clearing the filter.",
                    sensors.DescribeFilterState);

                sensors.Save();
            });
}

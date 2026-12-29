using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace WindowsCompanion.UI.Tests.Pages;

internal sealed class SensorsPage(Window window)
{
    internal void WaitUntilVisible() =>
        AutomationWait.Until(
            () => window.FindFirstDescendant(cf =>
                cf.ByAutomationId("Sensors.Save").And(cf.ByControlType(ControlType.Button)))
                is { IsOffscreen: false },
            "Sensors page did not become visible.");

    internal void SetFilter(string text)
    {
        // The AutoSuggestBox exposes no Value pattern, so FlaUI's Text setter would type
        // without clearing the previous term. Set the value on its inner edit instead.
        AutomationWait.Element(SearchEdit, "Sensors.SearchBox edit")
            .Patterns.Value.Pattern
            .SetValue(text);
        AutomationWait.Until(
            () => string.Equals(FilterText(), text, StringComparison.Ordinal),
            $"The sensor filter did not accept '{text}'.",
            DescribeFilterState);
    }

    internal void ClearFilter() => SetFilter(string.Empty);

    internal bool IsEmptyStateVisible()
    {
        var element = window.FindFirstDescendant(cf =>
            cf.ByAutomationId("Sensors.SearchEmpty"));
        return element is { IsOffscreen: false };
    }

    /// <summary>
    /// Whether the filter keeps the sensor's row, regardless of scroll position.
    /// Collapsed rows are absent from the UI Automation tree.
    /// </summary>
    internal bool IsSensorListed(string sensorId) =>
        window.FindFirstDescendant(cf =>
            cf.ByAutomationId($"{TogglePrefix}{sensorId}")) is not null;

    internal bool IsSensorVisible(string sensorId)
    {
        var element = window.FindFirstDescendant(cf =>
            cf.ByAutomationId($"Sensors.Toggle.{sensorId}"));
        return element is { IsOffscreen: false };
    }

    internal string DescribeFilterState()
    {
        var searchBox = window.FindFirstDescendant(cf => cf.ByAutomationId("Sensors.SearchBox"));
        var edit = SearchEdit();
        var list = window.FindFirstDescendant(cf => cf.ByAutomationId("Sensors.List"));
        var sensors = list is null
            ? Array.Empty<string>()
            : list.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
                .Select(static element => element.Properties.AutomationId.ValueOrDefault ?? string.Empty)
                .Where(static id => id.StartsWith(TogglePrefix, StringComparison.Ordinal))
                .Select(id =>
                {
                    var sensorId = id[TogglePrefix.Length..];
                    return IsSensorVisible(sensorId) ? sensorId : $"{sensorId} (offscreen)";
                })
                .ToArray();
        return string.Join(
            "; ",
            $"search box: {Describe(searchBox)}",
            $"inner edit: {Describe(edit)}",
            $"empty state visible: {IsEmptyStateVisible()}",
            $"listed sensors: [{string.Join(", ", sensors)}]");
    }

    private const string TogglePrefix = "Sensors.Toggle.";

    private AutomationElement? SearchEdit() =>
        window.FindFirstDescendant(cf => cf.ByAutomationId("Sensors.SearchBox"))
            ?.FindFirstDescendant(cf => cf.ByControlType(ControlType.Edit));

    private string? FilterText() =>
        SearchEdit() is { } edit && edit.Patterns.Value.TryGetPattern(out var value)
            ? value.Value.ValueOrDefault ?? string.Empty
            : null;

    private static string Describe(AutomationElement? element)
    {
        if (element is null) return "not found";
        var patterns = string.Join(",", element.GetSupportedPatterns().Select(static pattern => pattern.Name));
        var value = element.Patterns.Value.TryGetPattern(out var valuePattern)
            ? $"'{valuePattern.Value.ValueOrDefault}'"
            : "n/a";
        return $"type={element.ControlType} patterns=[{patterns}] value={value} "
               + $"focused={element.Properties.HasKeyboardFocus.ValueOrDefault}";
    }

    internal string SensorName(string sensorId) => Toggle(sensorId).Name;

    internal bool IsEnabled(string sensorId)
    {
        var element = Toggle(sensorId);
        return element.AsToggleButton().IsToggled == true;
    }

    internal string Preview(string sensorId) =>
        AutomationWait.Element(
                () => window.FindFirstDescendant(cf =>
                    cf.ByAutomationId($"Sensors.Preview.{sensorId}")),
                $"Sensors.Preview.{sensorId}")
            .Name;

    internal void SetEnabled(string sensorId, bool enabled)
    {
        var toggle = Toggle(sensorId).AsToggleButton();
        if (toggle.IsToggled != enabled) toggle.Toggle();
        AutomationWait.Until(
            () => Toggle(sensorId).AsToggleButton().IsToggled == enabled,
            $"Sensor '{sensorId}' did not reach the requested toggle state.");
    }

    internal void Save() =>
        AutomationWait.Element(
                () => window.FindFirstDescendant(cf =>
                    cf.ByAutomationId("Sensors.Save").And(cf.ByControlType(ControlType.Button))),
                "Sensors.Save")
            .AsButton()
            .Invoke();

    private AutomationElement Toggle(string sensorId) =>
        AutomationWait.Element(
            () => window.FindFirstDescendant(cf =>
                cf.ByAutomationId($"Sensors.Toggle.{sensorId}")
                    .And(cf.ByControlType(ControlType.Button))),
            $"Sensors.Toggle.{sensorId}");
}

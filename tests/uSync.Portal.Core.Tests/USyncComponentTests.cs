using System.Text.Json.Nodes;

using uSync.Portal.USync;

namespace uSync.Portal.Core.Tests;

public class USyncComponentTests
{
    private static USyncComponent.PerformRequest? Parse(string json)
        => USyncComponent.PerformRequest.From(JsonNode.Parse(json));

    [Fact]
    public void A_first_step_needs_no_request_id()
    {
        var r = Parse("""{ "action": "report", "group": "settings" }""");
        Assert.NotNull(r);
        Assert.Equal("Report", r.Action);
        Assert.Equal("Default", r.Set);
        Assert.Equal(0, r.StepNumber);
        Assert.Null(r.RequestId);
    }

    [Fact]
    public void A_later_step_keeps_its_request_id_and_options()
    {
        var id = Guid.NewGuid();
        var r = Parse($$"""{ "action": "Import", "group": "everything", "set": "Default", "force": true, "requestId": "{{id}}", "stepNumber": 3 }""");
        Assert.NotNull(r);
        Assert.Equal(id, r.RequestId);
        Assert.Equal(3, r.StepNumber);
        Assert.True(r.Force);
        Assert.Equal("import (force) everything", r.Describe());
    }

    [Theory]
    [InlineData("""{ "action": "Delete", "group": "settings" }""")]
    [InlineData("""{ "action": "Report" }""")]
    [InlineData("""{ "action": "Report", "group": "../settings" }""")]
    [InlineData("""{ "action": "Report", "group": "settings&x=1" }""")]
    [InlineData("""{ "action": "Report", "group": "settings", "set": "a b" }""")]
    [InlineData("""{ "action": "Report", "group": "settings", "requestId": "not-a-guid" }""")]
    [InlineData("""{ "action": "Report", "group": "settings", "stepNumber": 2 }""")]
    [InlineData("""{ "action": "Report", "group": "settings", "stepNumber": -1, "requestId": "6f1c1b6e-5d8e-4b7a-9a59-1f0f6f9f1a11" }""")]
    [InlineData("""{ "action": "Report", "group": "settings", "stepNumber": 101, "requestId": "6f1c1b6e-5d8e-4b7a-9a59-1f0f6f9f1a11" }""")]
    [InlineData("""{ "action": 1, "group": "settings" }""")]
    [InlineData("""[]""")]
    public void Bad_requests_are_refused(string json)
        => Assert.Null(Parse(json));

    [Theory]
    [InlineData("Default", true)]
    [InlineData("my-set_2", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("a/b", false)]
    [InlineData("a?b", false)]
    public void Names_are_plain(string? name, bool expected)
        => Assert.Equal(expected, USyncComponent.IsName(name));
}

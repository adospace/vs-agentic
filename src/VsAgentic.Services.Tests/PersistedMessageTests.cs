using System;
using System.Collections.Generic;
using System.Linq;
using VsAgentic.Services.Models;
using Xunit;

namespace VsAgentic.Services.Tests;

public class PersistedMessageTests
{
    [Fact]
    public void Clone_KeepsEveryProperty()
    {
        // A fork copies the transcript with Clone; a property added later
        // must not be lost in the copy (TaskStepId and TurnStepIds were).
        var message = new PersistedMessage
        {
            Ordinal = 7,
            ItemType = "ToolStep",
            Content = "c",
            ToolName = "Edit",
            Title = "t",
            Body = "b",
            BodyMode = "m",
            ExpanderTitle = "e",
            StatusText = "Error",
            StepId = "s1",
            ParentId = "p1",
            ImageFileNames = new List<string> { "a.png" },
            TaskStepId = "task",
            TurnStepIds = new List<string> { "s1", "s2" },
            CreatedUtc = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
        };

        var copy = message.Clone();

        Assert.NotSame(message, copy);
        foreach (var property in typeof(PersistedMessage).GetProperties())
            Assert.Equal(property.GetValue(message), property.GetValue(copy));
    }
}

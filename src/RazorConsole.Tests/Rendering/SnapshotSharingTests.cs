// Copyright (c) RazorConsole. All rights reserved.

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace RazorConsole.Tests.Rendering;

public sealed class SnapshotSharingTests
{
    [Fact]
    public async Task AChange_CopiesOnlyTheChangedNodeAndItsAncestors()
    {
        using var renderer = TestHelpers.CreateTestRenderer();
        var host = new Host();
        var first = (await renderer.MountComponentAsync(host, ParameterView.Empty, CancellationToken.None)).Root!;

        await renderer.Dispatcher.InvokeAsync(() => host.Child!.Show("changed"));
        var second = (await renderer.RefreshSnapshotAsync()).Root!;

        second.ShouldNotBeSameAs(first);
        second.Children[0].ShouldBeSameAs(first.Children[0]);
        second.Children[1].ShouldNotBeSameAs(first.Children[1]);
        second.Children[1].ID.ShouldBe(first.Children[1].ID);
        second.Children[1].Children[0].Text.ShouldBe("changed");

        // The earlier snapshot still shows its own render.
        first.Children[1].Children[0].Text.ShouldBe("initial");
    }

    [Fact]
    public async Task AComponentKey_MovesWithoutStayingOnTheNodeThatHadIt()
    {
        using var renderer = TestHelpers.CreateTestRenderer();
        var host = new KeyedHost();
        var first = (await renderer.MountComponentAsync(host, ParameterView.Empty, CancellationToken.None)).Root!;
        var span = first.Children[0];
        span.Key.ShouldBe("item");

        await renderer.Dispatcher.InvokeAsync(() => host.Child!.Prepend());
        var second = (await renderer.RefreshSnapshotAsync()).Root!;

        second.Children[0].TagName.ShouldBe("b");
        second.Children[0].Key.ShouldBe("item");
        second.Children[1].Key.ShouldBeNull();
        span.Key.ShouldBe("item");
    }

    private sealed class Host : ComponentBase
    {
        public Child? Child { get; private set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.OpenElement(1, "p");
            builder.AddContent(2, "static");
            builder.CloseElement();
            builder.OpenComponent<Child>(3);
            builder.AddComponentReferenceCapture(4, child => Child = (Child)child);
            builder.CloseComponent();
            builder.CloseElement();
        }
    }

    private sealed class Child : ComponentBase
    {
        private string _text = "initial";

        public void Show(string text)
        {
            _text = text;
            StateHasChanged();
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "span");
            builder.AddContent(1, _text);
            builder.CloseElement();
        }
    }

    private sealed class KeyedHost : ComponentBase
    {
        public Prependable? Child { get; private set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.OpenComponent<Prependable>(1);
            builder.SetKey("item");
            builder.AddComponentReferenceCapture(2, child => Child = (Prependable)child);
            builder.CloseComponent();
            builder.CloseElement();
        }
    }

    private sealed class Prependable : ComponentBase
    {
        private bool _prepended;

        public void Prepend()
        {
            _prepended = true;
            StateHasChanged();
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            if (_prepended)
            {
                builder.OpenElement(1, "b");
                builder.CloseElement();
            }

            builder.OpenElement(2, "span");
            builder.CloseElement();
        }
    }
}

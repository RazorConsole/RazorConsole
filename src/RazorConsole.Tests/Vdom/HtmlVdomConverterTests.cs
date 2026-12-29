// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Vdom;

namespace RazorConsole.Tests.Vdom;

public class HtmlVdomConverterTests
{
    [Fact]
    public void TryConvert_ReturnsRootNode_ForSimpleMarkup()
    {
        var success = HtmlVdomConverter.TryConvert("<div class='panel'><span>Hi</span></div>", out var root);

        success.ShouldBeTrue();
        root.ShouldNotBeNull();
        root.Kind.ShouldBe(VNodeKind.Element);
        root.TagName.ShouldBe("div");
        root.Attributes["class"].ShouldBe("panel");
        root.Children.ShouldHaveSingleItem();
        var textElement = root.Children[0];
        textElement.Kind.ShouldBe(VNodeKind.Element);
        textElement.TagName.ShouldBe("span");
        var text = textElement.Children[0];
        text.Kind.ShouldBe(VNodeKind.Text);
        text.Text.ShouldBe("Hi");
    }
}

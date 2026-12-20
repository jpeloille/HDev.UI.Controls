using System.Xml.Linq;
using HDev.UI.Designer.Model;

namespace HDev.UI.Designer.Tests;

public class DesignDocumentTests
{
    internal const string Sample =
        "<UserControl xmlns=\"https://github.com/avaloniaui\"\n" +
        "             xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n" +
        "             xmlns:hdev=\"clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls\"\n" +
        "             x:Class=\"Demo.ClientView\">\n" +
        "    <!-- Fiche client : le commentaire doit survivre -->\n" +
        "    <Grid RowDefinitions=\"Auto,*\"   Margin=\"16\">\n" +
        "        <Grid.Styles>\n" +
        "            <Style Selector=\"TextBlock\"><Setter Property=\"FontSize\" Value=\"14\"/></Style>\n" +
        "        </Grid.Styles>\n" +
        "        <TextBlock Text=\"{Binding Title}\"/>\n" +
        "        <StackPanel Grid.Row=\"1\" Spacing=\"8\">\n" +
        "            <hdev:HDevButton x:Name=\"Ok\" Text=\"OK\"/>\n" +
        "            <hdev:HDevButton Text=\"Annuler\"/>\n" +
        "        </StackPanel>\n" +
        "    </Grid>\n" +
        "</UserControl>\n";

    private static XElement Grid(DesignDocument d) => DesignDocument.ContentChildren(d.Root).Single();
    private static XElement Stack(DesignDocument d) => DesignDocument.ContentChildren(Grid(d)).ElementAt(1);

    [Fact]
    public void Round_trip_is_byte_identical()
    {
        var doc = DesignDocument.Parse(Sample);
        Assert.Equal(Sample, doc.Serialize());
    }

    [Fact]
    public void Setting_an_attribute_touches_nothing_else()
    {
        var doc = DesignDocument.Parse(Sample);
        doc.SetAttribute(Stack(doc), "Spacing", "12");
        Assert.Equal(Sample.Replace("Spacing=\"8\"", "Spacing=\"12\""), doc.Serialize());
        Assert.True(doc.IsDirty);
    }

    [Fact]
    public void Removing_an_attribute_with_null()
    {
        var doc = DesignDocument.Parse(Sample);
        doc.SetAttribute(Stack(doc), "Spacing", null);
        Assert.Equal(Sample.Replace(" Spacing=\"8\"", ""), doc.Serialize());
    }

    [Fact]
    public void Attached_and_prefixed_attribute_names()
    {
        var doc = DesignDocument.Parse(Sample);
        var stack = Stack(doc);
        Assert.Equal("1", doc.GetAttribute(stack, "Grid.Row"));
        var ok = DesignDocument.ContentChildren(stack).First();
        Assert.Equal("Ok", doc.GetAttribute(ok, "x:Name"));
        Assert.Equal("x:Name", DesignDocument.XamlNameOf(ok.Attributes().First()));
    }

    [Fact]
    public void Property_elements_and_directives_are_not_content()
    {
        var doc = DesignDocument.Parse(Sample);
        Assert.Equal(new[] { "TextBlock", "StackPanel" }, DesignDocument.ContentChildren(Grid(doc)).Select(e => e.Name.LocalName));
        Assert.DoesNotContain(DesignDocument.PropertyAttributes(doc.Root), a => a.Name.LocalName == "Class");
    }

    [Fact]
    public void Insert_into_a_self_closing_element_opens_an_indented_block()
    {
        var doc = DesignDocument.CreateNew();
        var canvas = DesignDocument.ContentChildren(doc.Root).Single();
        doc.Insert(canvas, XName.Get("TextBlock", XamlTypeResolver.AvaloniaNs), 0,
            new KeyValuePair<string, string?>[] { new("Text", "Bonjour"), new("Canvas.Left", "8") });
        Assert.Contains("    <Canvas>\n        <TextBlock Text=\"Bonjour\" Canvas.Left=\"8\" />\n    </Canvas>\n", doc.Serialize());
    }

    [Fact]
    public void Insert_between_siblings_keeps_their_indentation()
    {
        var doc = DesignDocument.Parse(Sample);
        var hdevButton = XName.Get("HDevButton", "clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls");
        doc.Insert(Stack(doc), hdevButton, 1, new KeyValuePair<string, string?>[] { new("Text", "Aide") });
        Assert.Contains(
            "            <hdev:HDevButton x:Name=\"Ok\" Text=\"OK\"/>\n" +
            "            <hdev:HDevButton Text=\"Aide\" />\n" +
            "            <hdev:HDevButton Text=\"Annuler\"/>\n", doc.Serialize());
    }

    [Fact]
    public void Insert_declares_a_missing_namespace_prefix_once()
    {
        var doc = DesignDocument.Parse("<UserControl xmlns=\"https://github.com/avaloniaui\"><StackPanel/></UserControl>");
        var stack = DesignDocument.ContentChildren(doc.Root).Single();
        var name = XName.Get("HDevButton", "clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls");
        doc.Insert(stack, name, 0);
        doc.Insert(stack, name, 1);
        var text = doc.Serialize();
        Assert.Contains("xmlns:hdev=\"clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls\"", text);
        Assert.Equal(1, CountOf(text, "xmlns:hdev="));
        Assert.Equal(2, CountOf(text, "<hdev:HDevButton"));
    }

    [Fact]
    public void Remove_takes_the_indentation_and_closes_an_emptied_parent()
    {
        var doc = DesignDocument.Parse(Sample);
        var stack = Stack(doc);
        foreach (var b in DesignDocument.ContentChildren(stack).ToList()) doc.Remove(b);
        Assert.Contains("        <StackPanel Grid.Row=\"1\" Spacing=\"8\" />\n    </Grid>", doc.Serialize());
    }

    [Fact]
    public void Root_cannot_be_removed()
    {
        var doc = DesignDocument.Parse(Sample);
        Assert.Throws<InvalidOperationException>(() => doc.Remove(doc.Root));
    }

    [Fact]
    public void Move_reparents_and_reindents_the_subtree()
    {
        var doc = DesignDocument.Parse(Sample);
        var stack = Stack(doc);
        doc.Move(stack, doc.Root, 0, new KeyValuePair<string, string?>[] { new("Grid.Row", null) });
        var text = doc.Serialize();
        Assert.Contains(
            "\n    <StackPanel Spacing=\"8\">\n" +
            "        <hdev:HDevButton x:Name=\"Ok\" Text=\"OK\"/>\n" +
            "        <hdev:HDevButton Text=\"Annuler\"/>\n" +
            "    </StackPanel>\n", text);
        Assert.Equal(new[] { "StackPanel", "Grid" }, DesignDocument.ContentChildren(doc.Root).Select(e => e.Name.LocalName));
    }

    [Fact]
    public void Move_within_the_same_parent_uses_the_index_before_removal()
    {
        var doc = DesignDocument.Parse(Sample);
        var stack = Stack(doc);
        var ok = DesignDocument.ContentChildren(stack).First();
        doc.Move(ok, stack, 2); // après « Annuler »
        Assert.Equal(new[] { "Annuler", "OK" }, DesignDocument.ContentChildren(stack).Select(e => e.Attribute("Text")!.Value));
    }

    [Fact]
    public void Move_into_its_own_descendant_is_refused()
    {
        var doc = DesignDocument.Parse(Sample);
        Assert.Throws<InvalidOperationException>(() => doc.Move(Grid(doc), Stack(doc), 0));
    }

    [Fact]
    public void Duplicate_drops_names_to_keep_them_unique()
    {
        var doc = DesignDocument.Parse(Sample);
        var ok = DesignDocument.ContentChildren(Stack(doc)).First();
        var copy = doc.Duplicate(ok);
        Assert.Null(doc.GetAttribute(copy, "x:Name"));
        Assert.Equal("OK", doc.GetAttribute(copy, "Text"));
        Assert.Equal(3, DesignDocument.ContentChildren(Stack(doc)).Count());
    }

    [Fact]
    public void Undo_and_redo_restore_the_exact_text()
    {
        var doc = DesignDocument.Parse(Sample);
        doc.SetAttribute(Stack(doc), "Spacing", "12");
        var after = doc.Serialize();
        doc.Remove(DesignDocument.ContentChildren(Stack(doc)).First());
        Assert.True(doc.Undo());
        Assert.Equal(after, doc.Serialize());
        Assert.True(doc.Undo());
        Assert.Equal(Sample, doc.Serialize());
        Assert.False(doc.Undo());
        Assert.True(doc.Redo());
        Assert.Equal(after, doc.Serialize());
    }

    [Fact]
    public void Nested_edits_make_a_single_undo_step_and_a_single_change()
    {
        var doc = DesignDocument.Parse(Sample);
        var changes = 0;
        doc.Changed += (_, _) => changes++;
        doc.Edit(() =>
        {
            doc.SetAttribute(Stack(doc), "Spacing", "4");
            doc.SetAttribute(Grid(doc), "Margin", "0");
        });
        Assert.Equal(1, changes);
        doc.Undo();
        Assert.Equal(Sample, doc.Serialize());
    }

    [Fact]
    public void Reload_clears_history_and_dirty_flag()
    {
        var doc = DesignDocument.Parse(Sample);
        doc.SetAttribute(Stack(doc), "Spacing", "12");
        doc.Reload(Sample);
        Assert.False(doc.IsDirty);
        Assert.False(doc.CanUndo);
    }

    [Fact]
    public void Invalid_xml_leaves_the_document_untouched()
    {
        var doc = DesignDocument.Parse(Sample);
        Assert.ThrowsAny<System.Xml.XmlException>(() => doc.Load("<Grid><oops></Grid>"));
        Assert.Equal(Sample, doc.Serialize());
    }

    [Fact]
    public void Paths_identify_elements_across_undo()
    {
        var doc = DesignDocument.Parse(Sample);
        var ok = DesignDocument.ContentChildren(Stack(doc)).First();
        var path = DesignDocument.PathOf(ok);
        Assert.Equal(new[] { 0, 1, 0 }, path);
        doc.SetAttribute(ok, "Text", "Valider");
        doc.Undo();
        Assert.Equal("OK", doc.FindByPath(path)!.Attribute("Text")!.Value);
        Assert.Null(doc.FindByPath(new[] { 9 }));
    }

    private static int CountOf(string text, string fragment)
    {
        var count = 0;
        for (var i = text.IndexOf(fragment, StringComparison.Ordinal); i >= 0; i = text.IndexOf(fragment, i + 1, StringComparison.Ordinal))
            count++;
        return count;
    }
}

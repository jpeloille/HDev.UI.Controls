using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Headless.XUnit;
using HDev.UI.Controls;
using HDev.UI.Designer.Model;

namespace HDev.UI.Designer.Tests;

public class CatalogTests
{
    [Fact]
    public void Resolver_understands_the_three_namespace_forms()
    {
        var r = new XamlTypeResolver();
        Assert.Equal(typeof(Grid), r.Resolve(XamlTypeResolver.AvaloniaNs, "Grid"));
        Assert.Equal(typeof(HDevButton), r.Resolve("clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls", "HDevButton"));
        Assert.Equal(typeof(HDevButton), r.Resolve("using:HDev.UI.Controls", "HDevButton"));
        Assert.Null(r.Resolve(XamlTypeResolver.AvaloniaNs, "NePasTrouver"));
        Assert.Null(r.Resolve("clr-namespace:X;assembly=AssemblageAbsent", "Y"));
    }

    [Fact]
    public void Resolver_writes_the_shortest_xaml_name()
    {
        var r = new XamlTypeResolver();
        Assert.Equal(XamlTypeResolver.AvaloniaNs, r.XamlNameFor(typeof(StackPanel)).NamespaceName);
        Assert.Equal("clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls", r.XamlNameFor(typeof(HDevCard)).NamespaceName);
    }

    [Fact]
    public void Values_are_parsed_in_invariant_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        try
        {
            Assert.True(XamlValues.TryParse("1.5", typeof(double), out var d, out _));
            Assert.Equal(1.5, d);
            Assert.Equal("1.5", XamlValues.Format(1.5));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("Auto", typeof(double))]
    [InlineData("primary", typeof(ButtonVariant))]
    [InlineData("4,8", typeof(Thickness))]
    [InlineData("#E95420", typeof(IBrush))]
    [InlineData("Auto,*,2*", typeof(RowDefinitions))]
    [InlineData("True", typeof(bool?))]
    [InlineData("SemiBold", typeof(FontWeight))]
    public void Common_xaml_values_parse(string text, Type type)
        => Assert.True(XamlValues.TryParse(text, type, out _, out var error), error);

    [Theory]
    [InlineData("abc", typeof(double))]
    [InlineData("Violet", typeof(ButtonVariant))]
    [InlineData("oui", typeof(bool))]
    public void Invalid_values_are_reported(string text, Type type)
    {
        Assert.False(XamlValues.TryParse(text, type, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void Formatting_round_trips()
    {
        Assert.Equal("4,8", XamlValues.Format(new Thickness(4, 8)));
        Assert.Equal("4", XamlValues.Format(new Thickness(4)));
        Assert.Equal("#E95420", XamlValues.Format(new SolidColorBrush(Color.Parse("#E95420"))));
        Assert.Equal("Auto", XamlValues.Format(double.NaN));
    }

    [Fact]
    public void Markup_extensions_are_recognised()
    {
        Assert.True(XamlValues.IsMarkupExtension("{Binding Name}"));
        Assert.True(XamlValues.IsMarkupExtension("  {DynamicResource X}"));
        Assert.False(XamlValues.IsMarkupExtension("{}texte entre accolades"));
        Assert.False(XamlValues.IsMarkupExtension("Bonjour"));
    }

    [AvaloniaFact]
    public void Inspector_lists_control_properties_by_category()
    {
        var props = PropertyCatalog.For(typeof(HDevButton));
        Assert.Contains(props, p => p.XamlName == "Text" && p.Category == PropertyCatalog.CategoryControl);
        Assert.Contains(props, p => p.XamlName == "Variant" && p.PropertyType == typeof(ButtonVariant));
        Assert.Contains(props, p => p.XamlName == "Width" && p.Category == PropertyCatalog.CategoryLayout);
        Assert.DoesNotContain(props, p => p.XamlName is "DataContext" or "Template" or "Name");
        // Rubriques dans l'ordre de l'inspecteur
        var order = props.Select(p => Array.IndexOf(PropertyCatalog.CategoryOrder, p.Category)).ToList();
        Assert.Equal(order.OrderBy(i => i), order);
    }

    [AvaloniaFact]
    public void Inspector_offers_the_parent_attached_properties()
    {
        Assert.Contains(PropertyCatalog.For(typeof(HDevButton), typeof(Grid)), p => p.XamlName == "Grid.Row" && p.IsAttached);
        Assert.Contains(PropertyCatalog.For(typeof(HDevButton), typeof(Canvas)), p => p.XamlName == "Canvas.Left");
        Assert.DoesNotContain(PropertyCatalog.For(typeof(HDevButton), typeof(StackPanel)), p => p.IsAttached);
        Assert.NotNull(PropertyCatalog.FindAttached("DockPanel.Dock", null));
    }

    [AvaloniaFact]
    public void Clr_properties_of_hdev_controls_are_editable()
    {
        // HDevSpinEdit.Increment est une propriété CLR, pas une StyledProperty
        var increment = PropertyCatalog.Find(typeof(HDevSpinEdit), "Increment");
        Assert.NotNull(increment);
        Assert.NotNull(increment!.Clr);
    }

    [AvaloniaFact]
    public void Toolbox_defaults_only_name_existing_properties()
    {
        var catalog = ControlCatalog.CreateDefault();
        Assert.True(catalog.Items.Count > 40);
        foreach (var item in catalog.Items)
            foreach (var name in item.Defaults.Keys)
                Assert.NotNull(PropertyCatalog.Find(item.Type, name));
        Assert.Equal("Bouton", catalog.Find(typeof(HDevButton))!.Defaults["Text"]);
    }

    [Theory]
    [InlineData(typeof(Grid), ContainerKind.Multiple)]
    [InlineData(typeof(Canvas), ContainerKind.Multiple)]
    [InlineData(typeof(Border), ContainerKind.Single)]
    [InlineData(typeof(HDevCard), ContainerKind.Single)]
    [InlineData(typeof(UserControl), ContainerKind.Single)]
    [InlineData(typeof(HDevTextBox), ContainerKind.None)]   // Border, mais son Child est interne
    [InlineData(typeof(HDevDateEdit), ContainerKind.None)]
    [InlineData(typeof(HDevMenuBar), ContainerKind.None)]   // Panel, mais il gère ses items
    [InlineData(typeof(HDevButton), ContainerKind.None)]
    public void Container_kinds(Type type, ContainerKind expected)
        => Assert.Equal(expected, ControlCatalog.ContainerKindOf(type));
}

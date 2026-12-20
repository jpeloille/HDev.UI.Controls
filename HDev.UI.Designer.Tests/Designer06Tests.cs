using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Windows.Input;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HDev.UI.Designer.Embedding;
using HDev.UI.Designer.Model;
using HDev.UI.Designer.Tests.Vm;

namespace HDev.UI.Designer.Tests.Vm
{
    public class SampleClient
    {
        public string Name { get; set; } = "";
        public string Email { get; set; } = "";
        public int Age { get; set; }
        public DateTime Since { get; set; }
    }

    public class SampleAddress
    {
        public string City { get; set; } = "";
    }

    /// <summary>Un ViewModel de vue tel qu'un projet en écrit : un titre déjà donné, le reste vide.</summary>
    public class ClientsViewModel : INotifyPropertyChanged
    {
        public string Title { get; set; } = "Mes clients";
        public string? Subtitle { get; set; }
        public ObservableCollection<SampleClient> Clients { get; } = new();
        public SampleClient? Selected { get; set; }
        public SampleAddress Address { get; set; } = new();
        public ICommand? Save { get; set; }

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { }
            remove { }
        }
    }

    public class OrdersViewModel
    {
        public List<string> Orders { get; set; } = new();
    }
}

namespace HDev.UI.Designer.Tests
{
    /// <summary>v0.6 : données de conception et sélecteur de liaison.</summary>
    public class Designer06Tests
    {
        private const string VmNs = "clr-namespace:HDev.UI.Designer.Tests.Vm;assembly=HDev.UI.Designer.Tests";

        private const string BoundView =
            "<UserControl xmlns=\"https://github.com/avaloniaui\"\n" +
            "             xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n" +
            "             xmlns:hdev=\"clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls\"\n" +
            "             xmlns:grid=\"clr-namespace:HDev.UI.DataGrid;assembly=HDev.UI.DataGrid\"\n" +
            "             xmlns:vm=\"" + VmNs + "\"\n" +
            "             x:DataType=\"vm:ClientsViewModel\"\n" +
            "             Width=\"600\" Height=\"400\">\n" +
            "    <StackPanel>\n" +
            "        <TextBlock Text=\"{Binding Title}\"/>\n" +
            "        <TextBlock Text=\"{Binding Address.City}\"/>\n" +
            "        <ListBox ItemsSource=\"{Binding Clients}\" Height=\"120\"/>\n" +
            "        <grid:HDevDataGrid ItemsSource=\"{Binding Clients}\" Width=\"500\" Height=\"200\"/>\n" +
            "    </StackPanel>\n" +
            "</UserControl>\n";

        private const string PlainView =
            "<UserControl xmlns=\"https://github.com/avaloniaui\"\n" +
            "             xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n" +
            "             xmlns:hdev=\"clr-namespace:HDev.UI.Controls;assembly=HDev.UI.Controls\"\n" +
            "             Width=\"400\" Height=\"300\">\n" +
            "    <StackPanel>\n" +
            "        <ListBox Height=\"120\"/>\n" +
            "        <hdev:HDevButton Text=\"OK\"/>\n" +
            "    </StackPanel>\n" +
            "</UserControl>\n";

        private sealed class Rig
        {
            public readonly List<JsonObject> Sent = new();
            public Window Window = null!;
            public EmbedSession Session = null!;
            public XamlTypeResolver Resolver = null!;

            public static Rig Open(string text)
            {
                var rig = new Rig { Resolver = new XamlTypeResolver() };
                rig.Resolver.AddAssembly(typeof(ClientsViewModel).Assembly);
                rig.Window = new Window { Width = 900, Height = 600 };
                rig.Session = new EmbedSession(rig.Window, rig.Resolver, ControlCatalog.CreateDefault(),
                    json => rig.Sent.Add((JsonObject)JsonNode.Parse(json.ToJsonString())!),
                    (_, _, _, _, _) => { });
                rig.Window.Show();
                rig.Send(new JsonObject { ["type"] = "open", ["path"] = "/tmp/Clients.axaml", ["text"] = text, ["width"] = 900, ["height"] = 600 });
                return rig;
            }

            public void Send(JsonObject message)
            {
                Session.Handle((JsonObject)JsonNode.Parse(message.ToJsonString())!);
                for (var i = 0; i < 3; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    Window.UpdateLayout();
                }
            }

            public JsonObject State => Sent.Last(m => (string?)m["type"] == "state");
            public DesignDocument Doc => Session.Document!;
            public T Live<T>() where T : Control => Session.Surface.GetVisualDescendants().OfType<T>().First();
        }

        // ═══════════════════════════════════════════════════════════════
        // MODÈLE
        // ═══════════════════════════════════════════════════════════════

        [Fact]
        public void Binding_paths_are_read_from_simple_bindings_only()
        {
            Assert.Equal("Clients", DesignData.BindingPath("{Binding Clients}"));
            Assert.Equal("Address.City", DesignData.BindingPath("{Binding Path=Address.City, Mode=TwoWay}"));
            Assert.Equal("Title", DesignData.BindingPath("{CompiledBinding Title}"));
            Assert.Equal(".", DesignData.BindingPath("{Binding}"));
            Assert.Null(DesignData.BindingPath("{Binding Text, ElementName=Other}"));
            Assert.Null(DesignData.BindingPath("{StaticResource Accent}"));
            Assert.Null(DesignData.BindingPath("Bonjour"));
        }

        [Fact]
        public void Samples_keep_constructor_values_and_fill_the_rest()
        {
            var vm = (ClientsViewModel)DesignData.Create(typeof(ClientsViewModel), out var error)!;
            Assert.Null(error);
            Assert.Equal("Mes clients", vm.Title); // la valeur du constructeur est gardée
            Assert.False(string.IsNullOrEmpty(vm.Subtitle));
            Assert.Equal(DesignData.SampleCount, vm.Clients.Count);
            Assert.All(vm.Clients, c => Assert.False(string.IsNullOrEmpty(c.Name)));
            Assert.Contains("@", vm.Clients[0].Email);
            Assert.NotEqual(vm.Clients[0].Name, vm.Clients[1].Name);
            Assert.False(string.IsNullOrEmpty(vm.Address.City));

            var orders = (OrdersViewModel)DesignData.Create(typeof(OrdersViewModel), out _)!;
            Assert.Equal(DesignData.SampleCount, orders.Orders.Count);
            Assert.Equal("Mes clients", DesignData.Evaluate(vm, "Title"));
            Assert.Equal(vm.Address.City, DesignData.Evaluate(vm, "Address.City"));
            Assert.Null(DesignData.Evaluate(vm, "Nope.City"));
        }

        [Fact]
        public void Members_are_classified_for_the_binding_picker()
        {
            var members = DesignData.Members(typeof(ClientsViewModel)).ToDictionary(m => m.Path);
            Assert.Equal("collection", members["Clients"].Kind);
            Assert.Equal("ObservableCollection<SampleClient>", members["Clients"].TypeName);
            Assert.Equal("command", members["Save"].Kind);
            Assert.Equal("value", members["Title"].Kind);
            Assert.Equal("value", members["Address.City"].Kind); // un niveau en dessous
            Assert.True(members.ContainsKey("Selected.Name"));
            Assert.False(members.ContainsKey("Title.Length")); // pas sous les types système
        }

        [Fact]
        public void View_model_is_found_in_every_declaration_style()
        {
            var resolver = new XamlTypeResolver();
            resolver.AddAssembly(typeof(ClientsViewModel).Assembly);
            XElement Root(string attributes, string body = "") => XElement.Parse(
                $"<UserControl xmlns=\"https://github.com/avaloniaui\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" " +
                $"xmlns:d=\"http://schemas.microsoft.com/expression/blend/2008\" xmlns:vm=\"{VmNs}\" {attributes}>{body}</UserControl>");

            Assert.Equal(typeof(ClientsViewModel), DesignData.ViewModelType(Root("x:DataType=\"vm:ClientsViewModel\""), resolver));
            Assert.Equal(typeof(OrdersViewModel), DesignData.ViewModelType(Root("d:DataContext=\"{d:DesignInstance vm:OrdersViewModel, IsDesignTimeCreatable=True}\""), resolver));
            // <Design.DataContext> passe avant x:DataType
            Assert.Equal(typeof(OrdersViewModel), DesignData.ViewModelType(
                Root("x:DataType=\"vm:ClientsViewModel\"", "<Design.DataContext><vm:OrdersViewModel/></Design.DataContext>"), resolver));
            Assert.Null(DesignData.ViewModelType(Root(""), resolver));

            var candidates = DesignData.ViewModelCandidates(new[] { typeof(ClientsViewModel).Assembly });
            Assert.Contains(typeof(ClientsViewModel), candidates);
            Assert.Contains(typeof(OrdersViewModel), candidates);
            Assert.DoesNotContain(typeof(SampleClient), candidates);
        }

        // ═══════════════════════════════════════════════════════════════
        // SURFACE
        // ═══════════════════════════════════════════════════════════════

        [AvaloniaFact]
        public void Lists_grids_and_texts_show_design_data()
        {
            var rig = Rig.Open(BoundView);
            var view = rig.Session.Surface.View!;
            Assert.Equal(typeof(ClientsViewModel), view.DesignDataType);
            Assert.Null(view.DesignDataError);
            Assert.Equal(4, view.BindingCount);

            var texts = rig.Session.Surface.GetVisualDescendants().OfType<TextBlock>().ToList();
            Assert.Contains(texts, t => t.Text == "Mes clients");
            var vm = (ClientsViewModel)view.DesignDataContext!;
            Assert.Contains(texts, t => t.Text == vm.Address.City);
            Assert.Equal(DesignData.SampleCount, rig.Live<ListBox>().ItemCount);
            var grid = rig.Live<HDev.UI.DataGrid.HDevDataGrid>();
            Assert.Equal(DesignData.SampleCount, grid.ItemsSource!.Cast<object>().Count());

            // Le texte du document n'a pas bougé : les données ne vivent que sur la surface
            Assert.Equal(BoundView, rig.Doc.Serialize());

            var designData = rig.State["designData"]!;
            Assert.True((bool)designData["enabled"]!);
            Assert.Equal("ClientsViewModel", (string?)designData["type"]);
            Assert.Equal(4, (int)designData["bindings"]!);

            // Désactivées : la liste est vide, la grille aussi
            rig.Send(new JsonObject { ["type"] = "command", ["name"] = "designData", ["value"] = false });
            Assert.Equal(0, rig.Live<ListBox>().ItemCount);
            Assert.False((bool)rig.State["designData"]!["enabled"]!);
            rig.Send(new JsonObject { ["type"] = "command", ["name"] = "designData", ["value"] = true });
            Assert.Equal(DesignData.SampleCount, rig.Live<ListBox>().ItemCount);
        }

        [AvaloniaFact]
        public void Binding_rows_and_paths_are_sent_with_the_properties()
        {
            var rig = Rig.Open(BoundView);
            var members = rig.State["bindingSource"]!["members"]!.AsArray();
            Assert.Contains(members, m => (string?)m!["path"] == "Clients" && (string?)m["kind"] == "collection");
            Assert.Contains(members, m => (string?)m!["path"] == "Save" && (string?)m["kind"] == "command");

            rig.Send(new JsonObject { ["type"] = "select", ["path"] = new JsonArray(0, 2) }); // ListBox
            var rows = rig.State["properties"]!.AsArray().ToDictionary(r => (string)r!["name"]!);
            var items = rows["ItemsSource"]!;
            Assert.Equal("binding", (string?)items["kind"]);
            Assert.Equal("Clients", (string?)items["binding"]);
            Assert.Equal("Données", (string?)items["category"]);
            Assert.Contains("5", (string?)items["effective"]);

            // Le sélecteur écrit une liaison ; on peut aussi la retirer
            rig.Send(new JsonObject { ["type"] = "set", ["name"] = "ItemsSource", ["value"] = "{Binding Clients}" });
            rig.Send(new JsonObject { ["type"] = "select", ["path"] = new JsonArray(0, 0) }); // TextBlock
            rig.Send(new JsonObject { ["type"] = "set", ["name"] = "Text", ["value"] = "{Binding Subtitle}" });
            Assert.Contains("Text=\"{Binding Subtitle}\"", rig.Doc.Serialize());
            var vm = (ClientsViewModel)rig.Session.Surface.View!.DesignDataContext!;
            Assert.Contains(rig.Session.Surface.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == vm.Subtitle);
            var text = rig.State["properties"]!.AsArray().First(r => (string?)r!["name"] == "Text")!;
            Assert.Equal("Subtitle", (string?)text["binding"]);
        }

        [AvaloniaFact]
        public void Choosing_a_view_model_declares_it_in_the_xaml()
        {
            var rig = Rig.Open(PlainView);
            Assert.Null(rig.State["designData"]!["type"]);
            Assert.Null(rig.State["bindingSource"]);
            Assert.Contains(rig.State["viewModels"]!.AsArray(), v => (string?)v!["id"] == typeof(ClientsViewModel).FullName);

            rig.Send(new JsonObject { ["type"] = "command", ["name"] = "setViewModel", ["value"] = typeof(ClientsViewModel).FullName });
            var xaml = rig.Doc.Serialize();
            Assert.Contains("x:DataType=\"vm:ClientsViewModel\"", xaml);
            Assert.Contains("xmlns:vm=\"" + VmNs + "\"", xaml);
            Assert.Contains("<Design.DataContext>", xaml);
            Assert.Contains("<vm:ClientsViewModel />", xaml);
            Assert.Equal("ClientsViewModel", (string?)rig.State["designData"]!["type"]);
            Assert.NotNull(rig.State["bindingSource"]);

            // La vue se relit telle quelle et l'on peut lier aussitôt
            rig.Send(new JsonObject { ["type"] = "select", ["path"] = new JsonArray(0, 0) });
            rig.Send(new JsonObject { ["type"] = "set", ["name"] = "ItemsSource", ["value"] = "{Binding Clients}" });
            Assert.Equal(DesignData.SampleCount, rig.Live<ListBox>().ItemCount);

            // Retirer : plus de ViewModel, une seule annulation le remet
            rig.Send(new JsonObject { ["type"] = "command", ["name"] = "setViewModel", ["value"] = "" });
            Assert.DoesNotContain("DataType", rig.Doc.Serialize());
            Assert.DoesNotContain("Design.DataContext", rig.Doc.Serialize());
            rig.Send(new JsonObject { ["type"] = "command", ["name"] = "undo" });
            Assert.Contains("<Design.DataContext>", rig.Doc.Serialize());
        }
    }
}

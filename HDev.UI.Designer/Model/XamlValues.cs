using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace HDev.UI.Designer.Model;

/// <summary>
/// Conversion texte XAML ⇄ valeur typée, pour les types qu'on sait éditer dans
/// l'inspecteur. Tout passe en culture invariante : un fichier .axaml écrit
/// « 1.5 », jamais « 1,5 », quelle que soit la culture de la machine.
/// </summary>
public static class XamlValues
{
    /// <summary>Une extension de balisage (<c>{Binding …}</c>, <c>{DynamicResource …}</c>) : non interprétée par le designer.</summary>
    public static bool IsMarkupExtension(string? text)
        => text is not null && text.TrimStart().StartsWith('{') && !text.TrimStart().StartsWith("{}", StringComparison.Ordinal);

    /// <summary>Le designer sait-il convertir du texte en <paramref name="type"/> ?</summary>
    public static bool IsEditable(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string) || type == typeof(bool) || type.IsEnum || IsNumeric(type)) return true;
        if (type == typeof(Thickness) || type == typeof(CornerRadius) || type == typeof(Color)
            || type == typeof(IBrush) || type == typeof(ISolidColorBrush) || type == typeof(SolidColorBrush)
            || type == typeof(FontFamily) || type == typeof(FontWeight) || type == typeof(GridLength)
            || type == typeof(RowDefinitions) || type == typeof(ColumnDefinitions)
            || type == typeof(Point) || type == typeof(Size) || type == typeof(TimeSpan)
            || type == typeof(DateTime) || type == typeof(object))
            return true;
        return false;
    }

    public static bool IsNumeric(Type type)
        => type == typeof(double) || type == typeof(float) || type == typeof(int) || type == typeof(long)
           || type == typeof(decimal) || type == typeof(short) || type == typeof(byte) || type == typeof(uint);

    /// <summary>Convertit un texte XAML en valeur de type <paramref name="type"/>.</summary>
    public static bool TryParse(string text, Type type, out object? value, out string? error)
    {
        value = null;
        error = null;
        var underlying = Nullable.GetUnderlyingType(type);
        if (underlying != null)
        {
            if (text.Length == 0 || text == "{x:Null}") return true;
            type = underlying;
        }

        var inv = CultureInfo.InvariantCulture;
        var t = text.Trim();
        try
        {
            if (type == typeof(string) || type == typeof(object)) { value = text; return true; }
            if (type == typeof(bool))
            {
                if (bool.TryParse(t, out var b)) { value = b; return true; }
                error = "Attendu : True ou False";
                return false;
            }
            if (type.IsEnum)
            {
                if (Enum.TryParse(type, t, ignoreCase: true, out var e) && e != null) { value = e; return true; }
                error = "Valeurs possibles : " + string.Join(", ", Enum.GetNames(type));
                return false;
            }
            if (type == typeof(double))
            {
                if (t.Equals("NaN", StringComparison.OrdinalIgnoreCase) || t.Equals("Auto", StringComparison.OrdinalIgnoreCase))
                { value = double.NaN; return true; }
                if (t.Equals("Infinity", StringComparison.OrdinalIgnoreCase)) { value = double.PositiveInfinity; return true; }
            }
            if (IsNumeric(type))
            {
                value = Convert.ChangeType(t, type, inv);
                return true;
            }
            if (type == typeof(Thickness)) { value = Thickness.Parse(t); return true; }
            if (type == typeof(CornerRadius)) { value = CornerRadius.Parse(t); return true; }
            if (type == typeof(Color)) { value = Color.Parse(t); return true; }
            if (type == typeof(IBrush) || type == typeof(ISolidColorBrush) || type == typeof(SolidColorBrush))
            {
                value = new SolidColorBrush(Color.Parse(t));
                return true;
            }
            if (type == typeof(FontFamily)) { value = new FontFamily(t); return true; }
            if (type == typeof(GridLength)) { value = GridLength.Parse(t); return true; }
            if (type == typeof(RowDefinitions)) { value = new RowDefinitions(t); return true; }
            if (type == typeof(ColumnDefinitions)) { value = new ColumnDefinitions(t); return true; }
            if (type == typeof(Point)) { value = Point.Parse(t); return true; }
            if (type == typeof(Size)) { value = Size.Parse(t); return true; }
            if (type == typeof(TimeSpan)) { value = TimeSpan.Parse(t, inv); return true; }
            if (type == typeof(DateTime)) { value = DateTime.Parse(t, inv); return true; }

            var converter = TypeDescriptor.GetConverter(type);
            if (converter.CanConvertFrom(typeof(string)))
            {
                value = converter.ConvertFromInvariantString(t);
                return true;
            }
            error = $"Type non éditable : {type.Name}";
            return false;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or InvalidCastException or NotSupportedException)
        {
            error = $"Valeur invalide pour {type.Name}";
            return false;
        }
    }

    /// <summary>Texte XAML d'une valeur (inverse de <see cref="TryParse"/>), pour afficher la valeur effective.</summary>
    public static string Format(object? value)
    {
        switch (value)
        {
            case null: return "";
            case string s: return s;
            case bool b: return b ? "True" : "False";
            case double d when double.IsNaN(d): return "Auto";
            case IFormattable f when value is double or float or decimal or int or long or short or byte or uint:
                return f.ToString(null, CultureInfo.InvariantCulture);
            case Thickness th:
                return th.Left == th.Right && th.Top == th.Bottom
                    ? th.Left == th.Top ? Num(th.Left) : $"{Num(th.Left)},{Num(th.Top)}"
                    : $"{Num(th.Left)},{Num(th.Top)},{Num(th.Right)},{Num(th.Bottom)}";
            case CornerRadius cr:
                return cr.TopLeft == cr.TopRight && cr.TopLeft == cr.BottomLeft && cr.TopLeft == cr.BottomRight
                    ? Num(cr.TopLeft)
                    : $"{Num(cr.TopLeft)},{Num(cr.TopRight)},{Num(cr.BottomRight)},{Num(cr.BottomLeft)}";
            case ISolidColorBrush sb: return FormatColor(sb.Color);
            case Color c: return FormatColor(c);
            case FontFamily ff: return ff.ToString();
            case IBrush: return "(pinceau)";
            default: return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }

        static string Num(double d) => d.ToString(CultureInfo.InvariantCulture);
    }

    public static string FormatColor(Color c)
        => c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
}

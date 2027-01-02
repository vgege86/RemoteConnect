namespace RemoteConnect.Core;

public static class SyncDifferences
{
    /// <summary>En qué difiere una versión sustituida de la actual; sin enseñar contraseñas.</summary>
    public static string Describe(SyncEntry old, SyncEntry current)
    {
        var differences = new List<string>();
        Add("nombre", old.Name, current.Name);
        if (old.Password != current.Password)
            differences.Add("contraseña distinta");
        if (old.CategoryId != current.CategoryId)
            differences.Add("categoría distinta");
        if (old is { Connection: { } a } && current is { Connection: { } b })
        {
            Add("dirección", a.Address, b.Address);
            Add("usuario", a.UserName, b.UserName);
            Add("descripción", a.Description, b.Description);
            Add("notas", a.Notes, b.Notes);
        }

        Add("usuario", old.Credential?.UserName ?? "", current.Credential?.UserName ?? "");
        Add("comando", old.Command?.Text ?? "", current.Command?.Text ?? "");
        return differences.Count > 0 ? ". Tenía: " + string.Join("; ", differences) : ". Cambiaban otras opciones";

        void Add(string label, string before, string now)
        {
            if (before != now)
                differences.Add($"{label} «{Shorten(before)}»");
        }
    }

    private static string Shorten(string text)
    {
        text = text.ReplaceLineEndings(" ");
        return text.Length <= 60 ? text : text[..60] + "…";
    }
}

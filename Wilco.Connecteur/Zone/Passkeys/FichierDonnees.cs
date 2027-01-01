namespace Wilco.Connecteur.Zone.Passkeys;

/// <summary>
///     Is a file of the data folder absent? Only if nothing has this name in a folder that can be read: a link whose disk is not mounted, or a
///     folder that may not be looked at, fails instead of passing for a first start (counts, revocations and keys would start again from nothing).
/// </summary>
public static class FichierDonnees
{
    /// <summary>True if the file is there, false if it is absent; throws if it cannot be known.</summary>
    public static bool Existe(string chemin)
    {
        if (File.Exists(chemin))
            return true;
        try
        {
            File.GetAttributes(chemin);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Folder not created yet: first start; reached through a link that leads nowhere: disk not mounted.
            for (var dossier = Path.GetDirectoryName(Path.GetFullPath(chemin)); dossier is not null && !Directory.Exists(dossier); dossier = Path.GetDirectoryName(dossier))
                if (new DirectoryInfo(dossier).LinkTarget is not null)
                    throw;
            return false;
        }
    }
}

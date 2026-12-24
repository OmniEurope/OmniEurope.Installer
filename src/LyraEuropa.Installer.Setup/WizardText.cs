namespace LyraEuropa.Installer.Setup;

/// <summary>
/// The wizard's French and English texts, with the product name as {0}. <see cref="French"/> follows
/// the language chosen on the first page.
/// </summary>
internal sealed class WizardText
{
    private readonly string _product;

    public WizardText(string product)
    {
        _product = product;
    }

    public bool French { get; set; } = true;

    public string Title => T("Installation de {0}", "{0} Setup");
    public string LangHeader => T("Bienvenue", "Welcome");
    public string LangInfo => T("Sélectionnez la langue d’installation, puis cliquez sur Suivant.", "Select the installation language, then click Next.");
    public string LangLabel => T("Langue :", "Language:");
    public string LicenseHeader => T("Contrat de licence", "License Agreement");
    public string LicenseInfo => T("Veuillez lire et accepter le contrat de licence.", "Please read and accept the license agreement.");
    public string Accept => T("J’accepte les termes du contrat de licence", "I accept the terms in the license agreement");
    public string LicenseMissing => T("Le texte du contrat de licence n’a pas pu être chargé.", "The license agreement text could not be loaded.");
    public string DirHeader => T("Dossier d’installation", "Installation Folder");
    public string DirInfo => T("{0} sera installé dans le dossier suivant. Cliquez sur Parcourir pour changer.", "{0} will be installed in the following folder. Click Browse to change.");
    public string DirLabel => T("Dossier :", "Folder:");
    public string Browse => T("Parcourir…", "Browse…");
    public string ProgressHeader => T("Installation en cours", "Installing");
    public string ProgressInfo => T("Veuillez patienter…", "Please wait…");
    public string CompleteHeader => T("Installation terminée", "Setup Complete");
    public string CompleteInfo => T("{0} a été installé avec succès.", "{0} has been installed successfully.");
    public string Launch => T("Lancer {0}", "Launch {0}");
    public string ViewLog => T("Voir le journal d’installation", "View installation log");
    public string Back => T("< Précédent", "< Back");
    public string Next => T("Suivant >", "Next >");
    public string Install => T("Installer", "Install");
    public string Cancel => T("Annuler", "Cancel");
    public string Close => T("Fermer", "Close");
    public string ScopeHeader => T("Type d’installation", "Installation Type");
    public string ScopeInfo => T("Pour qui installer {0} ?", "Who should {0} be installed for?");
    public string ForMe => T("Pour moi seulement", "Only for me");
    public string ForMeInfo => T("Dans votre profil, sans droits administrateur.", "In your profile, without administrator rights.");
    public string ForAll => T("Pour tous les utilisateurs de cet ordinateur", "For all users of this computer");
    public string ForAllInfo => T("Dans Program Files, avec des droits administrateur.", "In Program Files, with administrator rights.");
    public string ElevationDeclined => T("L’installation pour tous les utilisateurs demande des droits administrateur. Choisissez « Pour moi seulement » ou acceptez la demande de Windows.", "Installing for all users needs administrator rights. Choose \"Only for me\" or accept the Windows prompt.");
    public string MaintenanceHeader => T("{0} est déjà installé", "{0} is already installed");
    public string MaintenanceInfo => T("Choisissez une action :", "Choose an action:");
    public string Repair => T("Réparer", "Repair");
    public string RepairInfo => T("Réinstalle tous les fichiers de l’application.", "Reinstalls all application files.");
    public string Update => T("Mettre à jour", "Update");
    public string Uninstall => T("Désinstaller", "Uninstall");
    public string UninstallInfo => T("Supprime {0} de votre ordinateur.", "Removes {0} from your computer.");
    public string Repairing => T("Réparation en cours", "Repairing");
    public string Updating => T("Mise à jour en cours", "Updating");
    public string Uninstalling => T("Désinstallation en cours", "Uninstalling");
    public string RepairComplete => T("Réparation terminée", "Repair Complete");
    public string RepairCompleteInfo => T("{0} a été réparé avec succès.", "{0} has been repaired successfully.");
    public string UpdateComplete => T("Mise à jour terminée", "Update Complete");
    public string UpdateCompleteInfo => T("{0} a été mis à jour avec succès.", "{0} has been updated successfully.");
    public string UninstallComplete => T("Désinstallation terminée", "Uninstall Complete");
    public string UninstallCompleteInfo => T("{0} a été désinstallé avec succès.", "{0} has been uninstalled successfully.");

    public string ApplicationStillOpen => T(
        "{0} est encore ouvert. Enregistrez votre travail, puis fermez-le.\n\nFaut-il forcer sa fermeture ?\n\nOui : {0} est fermé tout de suite, dans toutes les sessions Windows, et le travail non enregistré est perdu.\nNon : l’installation attend encore quelques secondes que {0} soit fermé.\nAnnuler : rien n’est modifié.",
        "{0} is still open. Save your work, then close it.\n\nForce it to close?\n\nYes: {0} is closed at once, in every Windows session, and unsaved work is lost.\nNo: the setup waits a few more seconds for {0} to be closed.\nCancel: nothing is changed.");

    public string RestartRequired => T("Redémarrez l’ordinateur pour terminer : des fichiers étaient encore utilisés.", "Restart the computer to finish: some files were still in use.");

    public string MaintenanceHeaderUpdate(string installedVersion) => string.Format(Pick("{0} {1} est installé", "{0} {1} is installed"), _product, installedVersion);

    public string UpdateInfo(string version) => string.Format(Pick("Met à jour vers la version {1}.", "Updates to version {1}."), _product, version);

    public string SameVersionInfo(string version) => string.Format(Pick("Remplace l’installation existante par cette version {1}.", "Replaces the existing installation with this {1} build."), _product, version);

    public string DowngradeBlocked(string version, string installedVersion) => string.Format(
        Pick("Cette version ({1}) est plus ancienne que la version installée ({2}). L’installation est impossible.",
          "This version ({1}) is older than the installed version ({2}). Installation is not possible."),
        _product, version, installedVersion);

    public string FailedHeader => T("Échec de l’opération", "Operation Failed");

    /// <summary>The code, the <paramref name="cause"/> when the setup itself knows it, and where the log is (null when none was written).</summary>
    public string Failed(uint code, string? cause, string? logPath) =>
        $"Code {code}." + (cause is null ? string.Empty : " " + cause) + LogLine(logPath);

    /// <summary>
    /// Why the setup did not run again with administrator rights: the prompt was declined (no <paramref name="cause"/>), or
    /// Windows could not start it.
    /// </summary>
    public string ElevationProblem(string? cause, string? logPath) => cause is null
        ? ElevationDeclined
        : Pick("L’installation n’a pas pu démarrer avec des droits administrateur : ", "The setup could not start with administrator rights: ") + cause + LogLine(logPath);

    /// <summary>Why nothing is installed in the chosen folder: it already holds <paramref name="path"/>.</summary>
    public string FileInTheWay(string path) => Pick(
        "Ce dossier contient déjà un fichier que l’installation remplacerait :\n{0}\n\nRien n’a été modifié. Choisissez un autre dossier, ou déplacez ce fichier.",
        "This folder already holds a file that the installation would replace:\n{0}\n\nNothing was changed. Choose another folder, or move this file.")
        .Replace("{0}", path);

    private string LogLine(string? logPath) => "\n" + (logPath is null
        ? Pick("Aucun journal n’a pu être écrit.", "No log could be written.")
        : Pick("Le détail est dans le journal :", "The log has the details:") + "\n" + logPath);

    private string Pick(string french, string english) => French ? french : english;

    private string T(string french, string english) => string.Format(Pick(french, english), _product);
}

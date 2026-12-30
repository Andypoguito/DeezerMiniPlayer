using System;
using System.Globalization;

namespace DeezerMiniPlayer.Services;

/// <summary>
/// Zero-overhead automatic localization matching the user's PC language (CultureInfo.InstalledUICulture / CurrentUICulture).
/// Supports FR, EN, ES, DE, IT, PT natively with EN fallback.
/// </summary>
public static class AppStrings
{
    public static string LanguageCode { get; } = DetectSystemLanguage();

    private static string DetectSystemLanguage()
    {
        try
        {
            var ui = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
            if (IsSupported(ui))
                return ui;

            var installed = CultureInfo.InstalledUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
            if (IsSupported(installed))
                return installed;
        }
        catch
        {
        }

        return "en";
    }

    private static bool IsSupported(string code)
        => code is "fr" or "en" or "es" or "de" or "it" or "pt";

    private static string Pick(string fr, string en, string es, string de, string it, string pt) => LanguageCode switch
    {
        "fr" => fr,
        "es" => es,
        "de" => de,
        "it" => it,
        "pt" => pt,
        _ => en
    };

    // Context Menu
    public static string MenuLyricsMode => Pick(
        "Mode Paroles (L)",
        "Lyrics Mode (L)",
        "Modo Letras (L)",
        "Songtext-Modus (L)",
        "Modalità Testo (L)",
        "Modo Letras (L)");

    public static string MenuAlwaysOnTop => Pick(
        "Toujours au premier plan (Ctrl+T)",
        "Always on Top (Ctrl+T)",
        "Siempre visible (Ctrl+T)",
        "Immer im Vordergrund (Ctrl+T)",
        "Sempre in primo piano (Ctrl+T)",
        "Sempre visível (Ctrl+T)");

    public static string MenuFullScreen => Pick(
        "Plein écran (F11)",
        "Full Screen (F11)",
        "Pantalla completa (F11)",
        "Vollbild (F11)",
        "Schermo intero (F11)",
        "Tela cheia (F11)");

    public static string MenuUpdates => Pick(
        "Mises à jour (GitHub / .exe)...",
        "Updates (GitHub / .exe)...",
        "Actualizaciones (GitHub / .exe)...",
        "Updates (GitHub / .exe)...",
        "Aggiornamenti (GitHub / .exe)...",
        "Atualizações (GitHub / .exe)...");

    public static string MenuUpdateFromExe => Pick(
        "Mettre à jour depuis un .exe...",
        "Update from .exe...",
        "Actualizar desde un .exe...",
        "Aus .exe aktualisieren...",
        "Aggiorna da file .exe...",
        "Atualizar a partir de .exe...");

    public static string MenuQuit => Pick(
        "Quitter",
        "Quit",
        "Salir",
        "Beenden",
        "Esci",
        "Sair");

    public static string FormatAppCredit(string version, string dev) => string.Format(
        CultureInfo.InvariantCulture,
        Pick("v{0} · par {1}", "v{0} · by {1}", "v{0} · por {1}", "v{0} · von {1}", "v{0} · di {1}", "v{0} · por {1}"),
        version,
        dev);

    // Tooltips
    public static string TipLyrics => Pick(
        "Paroles (L)",
        "Lyrics (L)",
        "Letras (L)",
        "Songtext (L)",
        "Testo (L)",
        "Letras (L)");

    public static string TipPrevious => Pick(
        "Précédent",
        "Previous",
        "Anterior",
        "Zurück",
        "Precedente",
        "Anterior");

    public static string TipPlayPause => Pick(
        "Lecture / Pause (Espace)",
        "Play / Pause (Space)",
        "Reproducir / Pausar (Espacio)",
        "Wiedergabe / Pause (Leertaste)",
        "Riproduci / Pausa (Spazio)",
        "Reproduzir / Pausar (Espaço)");

    public static string TipNext => Pick(
        "Suivant",
        "Next",
        "Siguiente",
        "Weiter",
        "Successivo",
        "Seguinte");

    public static string TipMute => Pick(
        "Muet / Rétablir le son",
        "Mute / Unmute",
        "Silenciar / Activar sonido",
        "Stumm / Ton an",
        "Muto / Riattiva audio",
        "Silenciar / Ativar som");

    public static string TipMinimize => Pick(
        "Réduire",
        "Minimize",
        "Minimizar",
        "Minimieren",
        "Riduci a icona",
        "Minimizar");

    public static string TipFullScreen => Pick(
        "Plein écran (F11)",
        "Full Screen (F11)",
        "Pantalla completa (F11)",
        "Vollbild (F11)",
        "Schermo intero (F11)",
        "Tela cheia (F11)");

    public static string TipClose => Pick(
        "Fermer",
        "Close",
        "Cerrar",
        "Schließen",
        "Chiudi",
        "Fechar");

    public static string TipUpdateAvailable => Pick(
        "Nouvelle mise à jour disponible !",
        "New update available!",
        "¡Nueva actualización disponible!",
        "Neues Update verfügbar!",
        "Nuovo aggiornamento disponibile!",
        "Nova atualização disponível!");

    // Lyrics
    public static string SearchingLyrics => Pick(
        "Recherche des paroles...",
        "Searching for lyrics...",
        "Buscando letras...",
        "Suche nach Songtext...",
        "Ricerca del testo...",
        "Procurando letras...");

    public static string InstrumentalTrack => Pick(
        "Titre instrumental",
        "Instrumental track",
        "Pista instrumental",
        "Instrumentalstück",
        "Brano strumentale",
        "Faixa instrumental");

    public static string LyricsUnavailable => Pick(
        "Paroles indisponibles",
        "Lyrics unavailable",
        "Letras no disponibles",
        "Kein Songtext verfügbar",
        "Testo non disponibile",
        "Letras indisponíveis");

    // Updates Panel
    public static string UpdatesTitle => Pick(
        "Mises à jour",
        "Updates",
        "Actualizaciones",
        "Updates",
        "Aggiornamenti",
        "Atualizações");

    public static string GitHubRepoLabel => Pick(
        "Dépôt GitHub (modifiable si nouveau repo) :",
        "GitHub repository (editable if repo changes):",
        "Repositorio GitHub (editable si cambia):",
        "GitHub-Repository (bei neuem Repo änderbar):",
        "Repository GitHub (modificabile):",
        "Repositório GitHub (editável):");

    public static string CheckGitHubBtn => Pick(
        "Vérifier GitHub",
        "Check GitHub",
        "Comprobar GitHub",
        "GitHub prüfen",
        "Controlla GitHub",
        "Verificar GitHub");

    public static string FromExeBtn => Pick(
        "Depuis un .exe...",
        "From .exe...",
        "Desde .exe...",
        "Aus .exe...",
        "Da file .exe...",
        "De um .exe...");

    public static string FormatInstallNow(string ver) => string.Format(
        CultureInfo.InvariantCulture,
        Pick(
            "Installer la v{0} maintenant",
            "Install v{0} now",
            "Instalar v{0} ahora",
            "v{0} jetzt installieren",
            "Installa v{0} ora",
            "Instalar v{0} agora"),
        ver);

    public static string FormatCurrentVersion(string ver, string dev) => string.Format(
        CultureInfo.InvariantCulture,
        Pick(
            "Version actuelle : v{0} ({1})",
            "Current version: v{0} ({1})",
            "Versión actual: v{0} ({1})",
            "Aktuelle Version: v{0} ({1})",
            "Versione attuale: v{0} ({1})",
            "Versão atual: v{0} ({1})"),
        ver,
        dev);

    public static string RepoFormatError => Pick(
        "Format attendu : Propriétaire/Repo ou URL GitHub.",
        "Expected format: Owner/Repo or GitHub URL.",
        "Formato esperado: Autor/Repo o URL de GitHub.",
        "Erwartetes Format: Besitzer/Repo oder GitHub-URL.",
        "Formato atteso: Autore/Repo o URL GitHub.",
        "Formato esperado: Autor/Repo ou URL do GitHub.");

    public static string FormatCheckingRepo(string repo) => string.Format(
        CultureInfo.InvariantCulture,
        Pick("Vérification de {0}...", "Checking {0}...", "Comprobando {0}...", "Prüfe {0}...", "Controllo {0}...", "Verificando {0}..."),
        repo);

    public static string FormatDownloadingVersion(string ver) => string.Format(
        CultureInfo.InvariantCulture,
        Pick("Téléchargement de la v{0}...", "Downloading v{0}...", "Descargando v{0}...", "Lade v{0} herunter...", "Download v{0}...", "Baixando v{0}..."),
        ver);

    public static string UpdateRestarting => Pick(
        "Mise à jour lancée, redémarrage...",
        "Update started, restarting...",
        "Actualización iniciada, reiniciando...",
        "Update gestartet, Neustart...",
        "Aggiornamento avviato, riavvio...",
        "Atualização iniciada, reiniciando...");

    public static string UpdateFailed => Pick(
        "Échec de la mise à jour.",
        "Update failed.",
        "Error al actualizar.",
        "Update fehlgeschlagen.",
        "Aggiornamento non riuscito.",
        "Falha na atualização.");

    public static string ApplyingNewVersion => Pick(
        "Application de la nouvelle version...",
        "Applying new version...",
        "Aplicando nueva versión...",
        "Neue Version wird angewendet...",
        "Applicazione nuova versione...",
        "Aplicando nova versão...");

    public static string InvalidExeFile => Pick(
        "Ce fichier n'est pas un exécutable Windows (.exe) valide.",
        "This file is not a valid Windows executable (.exe).",
        "Este archivo no es un ejecutable de Windows (.exe) válido.",
        "Diese Datei ist keine gültige Windows-Programmdatei (.exe).",
        "Questo file non è un eseguibile Windows (.exe) valido.",
        "Este arquivo não é um executável válido do Windows (.exe).");

    public static string ExeNotFound => Pick(
        "Fichier .exe introuvable.",
        ".exe file not found.",
        "Archivo .exe no encontrado.",
        ".exe-Datei nicht gefunden.",
        "File .exe non trovato.",
        "Arquivo .exe não encontrado.");

    public static string SameRunningExeError => Pick(
        "Ce fichier est déjà l'exécutable en cours d'exécution.",
        "This file is already the running executable.",
        "Este archivo ya es el ejecutable en uso.",
        "Diese Datei wird bereits ausgeführt.",
        "Questo file è già l'eseguibile in uso.",
        "Este arquivo já está em execução.");

    public static string NoGitHubReleaseFound => Pick(
        "Aucune release publiée sur ce dépôt GitHub.",
        "No published release found on this GitHub repository.",
        "No hay versiones publicadas en este repositorio GitHub.",
        "Kein veröffentlichtes Release in diesem GitHub-Repo gefunden.",
        "Nessuna release pubblicata su questo repository GitHub.",
        "Nenhum lançamento publicado neste repositório GitHub.");

    public static string GitHubUnreachable => Pick(
        "Impossible de contacter GitHub.",
        "Unable to reach GitHub.",
        "No se pudo conectar con GitHub.",
        "GitHub ist nicht erreichbar.",
        "Impossibile contattare GitHub.",
        "Não foi possível conectar ao GitHub.");

    public static string FormatUpToDate(string ver) => string.Format(
        CultureInfo.InvariantCulture,
        Pick(
            "À jour (v{0} est la dernière version).",
            "Up to date (v{0} is the latest version).",
            "Actualizado (v{0} es la última versión).",
            "Aktuell (v{0} ist die neueste Version).",
            "Aggiornato (v{0} è l'ultima versione).",
            "Atualizado (v{0} é a versão mais recente)."),
        ver);

    public static string FormatNewVersionAvailable(string ver) => string.Format(
        CultureInfo.InvariantCulture,
        Pick(
            "Nouvelle version v{0} disponible !",
            "New version v{0} available!",
            "¡Nueva versión v{0} disponible!",
            "Neue Version v{0} verfügbar!",
            "Nuova versione v{0} disponibile!",
            "Nova versão v{0} disponível!"),
        ver);

    public static string PickExeDialogTitle => Pick(
        "Sélectionner la nouvelle version (.exe)",
        "Select new version (.exe)",
        "Seleccionar nueva versión (.exe)",
        "Neue Version auswählen (.exe)",
        "Seleziona nuova versione (.exe)",
        "Selecionar nova versão (.exe)");

    public static string ExeFileFilterName => Pick(
        "Exécutable Windows (.exe)",
        "Windows Executable (.exe)",
        "Ejecutable de Windows (.exe)",
        "Windows-Anwendung (.exe)",
        "Eseguibile Windows (.exe)",
        "Executável do Windows (.exe)");
}

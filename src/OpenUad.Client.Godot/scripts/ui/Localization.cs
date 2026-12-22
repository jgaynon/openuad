using System;
using System.Collections.Generic;

namespace OpenUad.Client.Godot;

/// <summary>
/// Lightweight localization catalog. English is the default and fallback; a starter set of primary menu,
/// options and result strings is translated, while unkeyed legacy UI text remains English.
/// </summary>
public static class Loc
{
    public static readonly (string Code, string Label)[] Languages =
    {
        ("en", "English"), ("de", "Deutsch"), ("fr", "Français"), ("es", "Español"),
    };

    public static string Language { get; set; } = "en";

    private static readonly Dictionary<string, Dictionary<string, string>> Strings = new(StringComparer.Ordinal)
    {
        ["menu.new"] = new() { ["de"] = "Neue Kampagne", ["fr"] = "Nouvelle campagne", ["es"] = "Nueva campaña" },
        ["menu.continue"] = new() { ["de"] = "Fortsetzen", ["fr"] = "Continuer", ["es"] = "Continuar" },
        ["menu.missions"] = new() { ["de"] = "Missionen & Schlachten", ["fr"] = "Missions & batailles", ["es"] = "Misiones y batallas" },
        ["menu.options"] = new() { ["de"] = "Optionen", ["fr"] = "Options", ["es"] = "Opciones" },
        ["menu.load"] = new() { ["de"] = "Spiel laden", ["fr"] = "Charger une partie", ["es"] = "Cargar partida" },
        ["menu.feedback"] = new() { ["de"] = "Feedback senden", ["fr"] = "Envoyer un avis", ["es"] = "Enviar comentarios" },
        ["menu.quit"] = new() { ["de"] = "Beenden", ["fr"] = "Quitter", ["es"] = "Salir" },
        ["options.title"] = new() { ["de"] = "Optionen", ["fr"] = "Options", ["es"] = "Opciones" },
        ["options.back"] = new() { ["de"] = "Zurück", ["fr"] = "Retour", ["es"] = "Atrás" },
        ["options.audio"] = new() { ["de"] = "Audio", ["fr"] = "Audio", ["es"] = "Audio" },
        ["options.graphics"] = new() { ["de"] = "Grafik und Anzeige", ["fr"] = "Graphiques et affichage", ["es"] = "Gráficos y pantalla" },
        ["options.bindings"] = new() { ["de"] = "Tastenbelegung", ["fr"] = "Raccourcis clavier", ["es"] = "Atajos de teclado" },
        ["options.language"] = new() { ["de"] = "Sprache", ["fr"] = "Langue", ["es"] = "Idioma" },
        ["options.master"] = new() { ["de"] = "Gesamtlautstärke", ["fr"] = "Volume général", ["es"] = "Volumen general" },
        ["options.music"] = new() { ["de"] = "Musiklautstärke", ["fr"] = "Volume musique", ["es"] = "Volumen música" },
        ["options.sfx"] = new() { ["de"] = "Effektlautstärke", ["fr"] = "Volume effets", ["es"] = "Volumen efectos" },
        ["options.fullscreen"] = new() { ["de"] = "Vollbild", ["fr"] = "Plein écran", ["es"] = "Pantalla completa" },
        ["options.vsync"] = new() { ["de"] = "VSync", ["fr"] = "VSync", ["es"] = "VSync" },
        ["options.fps"] = new() { ["de"] = "Bildratenlimit", ["fr"] = "Limite d'images", ["es"] = "Límite de FPS" },
        ["options.resolution"] = new() { ["de"] = "Auflösung", ["fr"] = "Résolution", ["es"] = "Resolución" },
        ["options.render"] = new() { ["de"] = "3D-Skalierung", ["fr"] = "Échelle 3D", ["es"] = "Escala 3D" },
        ["options.reset"] = new() { ["de"] = "Standard wiederherstellen", ["fr"] = "Rétablir les valeurs par défaut", ["es"] = "Restablecer valores" },
        ["options.save"] = new() { ["de"] = "Speichern & schließen", ["fr"] = "Enregistrer & fermer", ["es"] = "Guardar y cerrar" },
        ["options.unlimited"] = new() { ["de"] = "Unbegrenzt", ["fr"] = "Illimité", ["es"] = "Sin límite" },
    };

    public static string T(string key, string fallback)
    {
        if (string.IsNullOrEmpty(Language) || Language == "en") return fallback;
        return Strings.TryGetValue(key, out var byLanguage) && byLanguage.TryGetValue(Language, out string? translated) ? translated : fallback;
    }

    public static bool IsSupported(string? code) => code is not null &&
        Array.Exists(Languages, l => l.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
}

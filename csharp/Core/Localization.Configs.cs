using System;
using System.Collections.Generic;

namespace RustPixel.Core
{
    // Configs text. Kept in its own table so the generated translation files are
    // untouched; T() reads it right after the main table.
    internal static partial class Localization
    {
        internal static readonly Dictionary<string, string> ConfigsTable = BuildConfigsTable();

        private static Dictionary<string, string> BuildConfigsTable()
        {
            var t = new Dictionary<string, string>(StringComparer.Ordinal);
            void Add(string en, string ru, string es, string fr, string de)
            {
                string key = "\u001f" + en;
                t[RussianCode + key] = ru;
                t[SpanishCode + key] = es;
                t[FrenchCode + key] = fr;
                t[GermanCode + key] = de;
            }

            Add("Configs", "Конфиги", "Configuraciones", "Configurations", "Konfigurationen");
            Add("Share or load a look", "Обмен стилем", "Comparte un estilo", "Partager un style", "Look teilen");
            Add("YOUR LOOK", "ВАШ СТИЛЬ", "TU ESTILO", "TON STYLE", "DEIN LOOK");
            Add("This text holds only the look: shape, size, colours, glass and motion. No account, no path, no language.",
                "Здесь только вид: форма, размер, цвета, стекло и анимация. Без аккаунтов, путей и языка.",
                "Solo el aspecto: forma, tamaño, colores, cristal y movimiento. Sin cuentas, rutas ni idioma.",
                "Seulement l'apparence : forme, taille, couleurs, verre et mouvement. Sans compte, chemin ni langue.",
                "Nur der Look: Form, Größe, Farben, Glas und Bewegung. Kein Konto, kein Pfad, keine Sprache.");
            Add("Copy config", "Копировать", "Copiar config", "Copier", "Config kopieren");
            Add("Copied.", "Скопировано.", "Copiado.", "Copié.", "Kopiert.");
            Add("ADD A PROFILE", "ДОБАВИТЬ ПРОФИЛЬ", "AÑADIR UN PERFIL", "AJOUTER UN PROFIL", "PROFIL HINZUFÜGEN");
            Add("Profile name", "Имя профиля", "Nombre", "Nom", "Profilname");
            Add("For example: Sunset notch", "Например: Sunset", "Por ejemplo: Sunset", "Par exemple : Sunset", "Zum Beispiel: Sunset");
            Add("Paste a config here", "Вставьте конфиг сюда", "Pega un config aquí", "Collez une config ici", "Config hier einfügen");
            Add("Paste", "Вставить", "Pegar", "Coller", "Einfügen");
            Add("Add profile", "Добавить", "Añadir", "Ajouter", "Anlegen");
            Add("PROFILES", "ПРОФИЛИ", "PERFILES", "PROFILS", "PROFILE");
            Add("No profiles yet. Paste a config above.", "Профилей пока нет. Вставьте конфиг выше.",
                "Aún no hay perfiles. Pega un config arriba.", "Aucun profil. Collez une config ci-dessus.",
                "Noch keine Profile. Config oben einfügen.");
            Add("Use", "Включить", "Usar", "Utiliser", "Nutzen");
            Add("Rename", "Имя", "Cambiar", "Renommer", "Benennen");
            Add("Delete", "Удалить", "Borrar", "Effacer", "Löschen");
            Add("In use", "Активен", "En uso", "Actif", "Aktiv");
            Add("Built-in look", "Стандартный вид", "Estilo base", "Style par défaut", "Standard-Look");
            Add("Save", "Готово", "Guardar", "Garder", "Speichern");

            Add("This text is not a config.", "Это не конфиг.", "Esto no es un config.",
                "Ce n'est pas une config.", "Das ist keine Config.");
            Add("This config is from a newer RustPixel.", "Конфиг от новой версии.", "Config de una versión más nueva.",
                "Config d'une version plus récente.", "Config aus einer neueren Version.");
            Add("This config has no settings.", "В конфиге нет настроек.", "El config no tiene ajustes.",
                "La config est vide.", "Die Config hat keine Werte.");
            Add("Give the profile a name.", "Введите имя профиля.", "Pon un nombre al perfil.",
                "Donnez un nom au profil.", "Gib dem Profil einen Namen.");
            Add("That name is already used.", "Такое имя уже есть.", "Ese nombre ya existe.",
                "Ce nom existe déjà.", "Dieser Name ist schon da.");
            Add("No room for more profiles.", "Больше профилей нельзя.", "No caben más perfiles.",
                "Plus de place pour des profils.", "Kein Platz für mehr Profile.");
            Add("That profile is gone.", "Профиль не найден.", "Ese perfil no está.",
                "Ce profil a disparu.", "Dieses Profil fehlt.");
            Add("Profile added.", "Профиль добавлен.", "Perfil añadido.", "Profil ajouté.", "Profil angelegt.");
            Add("Profile deleted.", "Профиль удалён.", "Perfil borrado.", "Profil supprimé.", "Profil gelöscht.");
            Add("Profile copied.", "Профиль скопирован.", "Perfil copiado.", "Profil copié.", "Profil kopiert.");
            Add("Your look is back to the built-in style.", "Снова стандартный вид.", "Vuelve el estilo base.",
                "Retour au style par défaut.", "Wieder Standard-Look.");
            Add("The look is in use.", "Стиль включён.", "El estilo está en uso.", "Le style est actif.", "Der Look ist aktiv.");
            Add("Share your look, or load a look from a friend",
                "Отдайте свой стиль или возьмите чужой",
                "Comparte tu aspecto o carga el de un amigo",
                "Partage ton style ou charge celui d'un ami",
                "Teile deinen Look oder lade den eines Freundes");
            Add("A config is one short line. Send it in a chat, paste it here, and the island looks the same.",
                "Конфиг — одна короткая строка. Отправьте её в чат, вставьте здесь, и островок будет таким же.",
                "Un config es una línea corta. Envíala en un chat, pégala aquí y la isla se ve igual.",
                "Une config tient en une ligne. Envoyez-la, collez-la ici, et l'île est identique.",
                "Eine Config ist eine kurze Zeile. Schicke sie, füge sie hier ein, und die Insel sieht gleich aus.");
            return t;
        }
    }
}

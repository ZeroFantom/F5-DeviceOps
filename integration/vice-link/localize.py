#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""Apply F5's optional Russian menu to a clean Vice Link 0.25.1 checkout.

Vice Link / GotTwoApples by TideOPL and contributors. Retain the upstream LICENSE,
AUTHORS.md, NOTICE.md, LICENSE-ATTRIBUTION.md and LICENSES with the modified source.
This tool only edits UI sources, language preferences and the language log field.
No download, build, game startup, or network operation is performed.
"""
import argparse
import re
import subprocess
from pathlib import Path

REVISION = "1dff5b483fe231653755e12fa9b57efdf5db1c59"
UI = "crates/vicelink-mp-ui/src/"
NOTICE = "// Modified by F5 DeviceOps on 2026-12-28 for optional Russian UI support.\n"
SPDX = "// SPDX-License-Identifier: GPL-3.0-or-later\n"


def git(root, *args):
    return subprocess.check_output(["git", "-C", str(root), *args], text=True, encoding="utf-8").strip()


def replace(value, old, new, count=1):
    if value.count(old) != count:
        raise ValueError(f"Unexpected upstream context: {old[:64]!r}")
    return value.replace(old, new)


def section(value, start, end, new):
    first = value.index(start)
    last = value.index(end, first)
    return value[:first] + new + value[last:]


def dictionary(source):
    """Match every key, in order, and keep the original Rust Unicode escapes."""
    entries = []
    for key, count in (("EXACT", 510), ("PATTERNS", 60)):
        body = source.split(f"const {key}:", 1)[1].split("= &[", 1)[1].split("\n];", 1)[0]
        labels = re.findall(r'^\s*\("((?:[^"\\]|\\.)*)",', body, re.MULTILINE)
        if len(labels) != count:
            raise ValueError(f"Unexpected {key} length")
        entries.extend((key[0], text) for text in labels)
    rows = Path(__file__).with_name("ru.tsv").read_text(encoding="utf-8").splitlines()
    if len(rows) != len(entries):
        raise ValueError("Incomplete Russian dictionary")
    tables = {"E": [], "P": []}
    for line, ((expected, label), row) in enumerate(zip(entries, rows), 1):
        category, original, translation = row.split("\t")
        indices = sorted(re.findall(r"(?<!u)\{(\d+)\}", translation))
        escapes = re.findall(r"\\u\{[a-fA-F0-9]+\}", original)
        plain = re.sub(r"\\u\{[a-fA-F0-9]+\}|\{\d+\}", "", translation)
        if (category != expected or original != label or not translation.strip()
                or indices != [str(i) for i in range(label.count("{}"))]
                or re.findall(r"\\u\{[a-fA-F0-9]+\}", translation) != escapes
                or re.search(r'["\\{}\x00-\x1f]', plain)):
            raise ValueError(f"Invalid translation, placeholder or escape at ru.tsv line {line}")
        tables[category].append(f'    ("{label}", "{translation}"),\n')
    return (SPDX + NOTICE + "// Derived from Vice Link 0.25.1 by TideOPL and contributors. See AUTHORS.md.\n"
            + "const RU_EXACT: &[(&str, &str)] = &[\n" + "".join(tables["E"]) + "];\n"
            + "const RU_PATTERNS: &[(&str, &str)] = &[\n" + "".join(tables["P"]) + "];\n")


LANGUAGE = '''include!("ru.rs");

/// Stable choice indices preserve the original English and Arabic menu order.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u8)]
pub enum Language {
    #[default]
    English,
    Arabic,
    Russian,
}

impl Language {
    pub fn from_index(index: usize) -> Option<Self> {
        [Self::English, Self::Arabic, Self::Russian].get(index).copied()
    }

    pub fn parse(value: &str) -> Option<Self> {
        match value.trim().to_ascii_lowercase().as_str() {
            "en" | "english" => Some(Self::English),
            "ar" | "arabic" => Some(Self::Arabic),
            "ru" | "russian" => Some(Self::Russian),
            _ => None,
        }
    }

    pub const fn code(self) -> &'static str {
        match self {
            Self::English => "en",
            Self::Arabic => "ar",
            Self::Russian => "ru",
        }
    }
}

#[cfg(not(test))]
static LANGUAGE: std::sync::atomic::AtomicU8 = std::sync::atomic::AtomicU8::new(Language::English as u8);

#[cfg(test)]
thread_local! {
    static LANGUAGE: std::cell::Cell<Language> = const { std::cell::Cell::new(Language::English) };
}

pub fn set_language(language: Language) {
    #[cfg(not(test))]
    LANGUAGE.store(language as u8, std::sync::atomic::Ordering::Relaxed);
    #[cfg(test)]
    LANGUAGE.with(|slot| slot.set(language));
}

fn language() -> Language {
    #[cfg(not(test))]
    return Language::from_index(LANGUAGE.load(std::sync::atomic::Ordering::Relaxed) as usize).unwrap_or_default();
    #[cfg(test)]
    return LANGUAGE.with(|slot| slot.get());
}

/// Kept for the stock preview and Arabic layout tests.
pub fn set_arabic(on: bool) {
    set_language(if on { Language::Arabic } else { Language::English });
}

pub fn arabic() -> bool {
    language() == Language::Arabic
}

'''


TESTS = r'''
#[cfg(test)]
mod f5_russian {
    use super::*;
    use crate::{FontAtlas, FontTier};

    #[test]
    fn language_indices_codes_and_labels_round_trip() {
        for (index, code) in ["en", "ar", "ru"].iter().enumerate() {
            let lang = Language::parse(code).unwrap();
            assert_eq!(Language::from_index(index), Some(lang));
            assert_eq!(lang.code(), *code);
        }
        assert_eq!(Language::parse(" Russian "), Some(Language::Russian));
        assert_eq!(Language::parse("x"), None);
        assert_eq!(Language::from_index(3), None);
        set_language(Language::Russian);
        assert!(!arabic());
        assert_eq!(tr("\u{E020}Settings  \u{203A}"), "\u{E020}Настройки  \u{203A}");
        assert_eq!(tr("Option 3 of 12"), "Вариант 3 из 12");
        assert_eq!(tr("Kai joined the game"), "Kai входит в игру");
        assert_eq!(tr("Online joined the game"), "Online входит в игру");
        assert_eq!(tr("Chat · Online"), "Чат · Сетевая игра");
        assert_eq!(tr("updated just now"), "Обновлено только что");
        assert_eq!(tr("7 servers up · 41 players online · updated 3 min ago"),
                   "Активных серверов · 7 · Игроков в сети · 41 · Обновлено 3 мин назад");
        assert_eq!(tr("1 server up · 1 player online · updated 8 s ago"),
                   "1 сервер доступен · 1 игрок в сети · Обновлено 8 с назад");
        assert_eq!(tr("A whispers: {0}"), "A шепчет вам · {0}");
        assert_eq!(tr(&typed("Settings")), "Settings");
        { let _guard = raw(); assert_eq!(tr("Online"), "Online"); }
        set_language(Language::Arabic);
        assert!(arabic());
        assert_eq!(tr("Settings"), "الإعدادات");
        set_language(Language::English);
        assert_eq!(tr("Settings"), "Settings");
    }

    #[test]
    fn all_keys_and_translated_glyphs_are_present() {
        assert_eq!((RU_EXACT.len(), RU_PATTERNS.len()), (510, 60));
        set_language(Language::Russian);
        let atlas = FontAtlas::builtin();
        let alphabet = crate::canonical_charset();
        for ((key, _), (translated_key, value)) in EXACT.iter().chain(PATTERNS).zip(RU_EXACT.iter().chain(RU_PATTERNS)) {
            assert_eq!(key, translated_key);
            let input = key.replacen("{}", "23", 1).replace("{}", "87");
            let expected = value.replace("{0}", "23").replace("{1}", "87");
            assert_eq!(tr(&input), expected, "{input}");
            for ch in value.chars() {
                assert!(alphabet.contains(&ch), "missing {ch:?}");
            }
        }
        for ch in ('А'..='я').chain(['Ё', 'ё']) {
            for tier in [FontTier::Small, FontTier::Large, FontTier::Display] {
                let glyph = atlas.glyph_in_tier(tier, ch).unwrap();
                assert!(glyph.width > 0 && glyph.height > 0 && glyph.advance > 0.0);
            }
        }
    }
}
'''


def overlay(source):
    source = section(source, "#[cfg(not(test))]\nstatic ARABIC:", "thread_local! {\n    static RAW:", LANGUAGE)
    source = replace(source, "English, or Arabic.", "English, Arabic, or Russian.")
    source = replace(source, "fn exact()", "fn exact(language: Language)")
    source = replace(source, "    MAP.get_or_init(|| EXACT.iter().copied().collect())",
                     """    static RUSSIAN: OnceLock<HashMap<&'static str, &'static str>> = OnceLock::new();
    if language == Language::Russian {
        RUSSIAN.get_or_init(|| RU_EXACT.iter().copied().collect())
    } else {
        MAP.get_or_init(|| EXACT.iter().copied().collect())
    }""")
    source = replace(source, "fn one(core: &str)", "fn one(core: &str, language: Language)")
    source = replace(source, "exact().get(core)", "exact(language).get(core)")
    # The browser joins translated statistics with middle dots. A final timer pattern
    # must not capture the entire list, and user-provided chat text must stay intact.
    source = replace(source, "for (pat, out) in PATTERNS {",
                     """if language == Language::Russian {
        match core {
            "1 server up" => return Some("1 сервер доступен".to_owned()),
            "1 player online" => return Some("1 игрок в сети".to_owned()),
            "updating" => return Some("Обновление…".to_owned()),
            _ if core.contains(" · ") && !core.contains(" whispers: ") => return None,
            _ => {}
        }
    }
    let patterns = if language == Language::Russian { RU_PATTERNS } else { PATTERNS };
    for (pat, out) in patterns {""")
    source = replace(source, "            let mut s = (*out).to_owned();",
                     """            if language == Language::Russian {
                if *pat == "updated {}" {
                    let when = caps[0];
                    let time = when.split_once(' ').is_some_and(|(n, unit)|
                        n.parse::<u64>().is_ok() && matches!(unit, "min ago" | "s ago"));
                    if (time || when == "just now") && let Some(local) = one(when, language) {
                        return Some(out.replace("{0}", &local));
                    }
                }
                // Read placeholders from the template once. Never interpret braces in a player's name or message.
                let mut result = String::new();
                let mut template = *out;
                while let Some((head, rest)) = template.split_once('{') {
                    let (index, tail) = rest.split_once('}')?;
                    result.push_str(head);
                    result.push_str(caps.get(index.parse::<usize>().ok()?)?);
                    template = tail;
                }
                result.push_str(template);
                return Some(result);
            }
            let mut s = (*out).to_owned();""")
    source = replace(source, "let c = exact().get(c).copied().unwrap_or(c);",
                     "let c = exact(language).get(c).copied().unwrap_or(c);")
    source = replace(source, "if !arabic() || text.is_empty()", "let lang = language();\n    if lang == Language::English || text.is_empty()")
    source = replace(source, "one(core)", "one(core, lang)")
    source = replace(source, "one(mid)", "one(mid, lang)")
    return source + TESTS


# Emergency bitmap font when even GDI / Segoe UI is unavailable.
GLYPHS = '''
        'А' | 'а' => (ascii_5x7('A'), Accent::None),
        'Б' | 'б' => ([31, 16, 16, 30, 17, 17, 30], Accent::None),
        'В' | 'в' => (ascii_5x7('B'), Accent::None),
        'Г' | 'г' => ([31, 16, 16, 16, 16, 16, 16], Accent::None),
        'Д' | 'д' => ([14, 10, 10, 10, 10, 31, 17], Accent::None),
        'Е' | 'е' => (ascii_5x7('E'), Accent::None),
        'Ё' | 'ё' => (ascii_5x7('E'), Accent::Diaeresis),
        'Ж' | 'ж' => ([21, 21, 21, 14, 21, 21, 21], Accent::None),
        'З' | 'з' => ([14, 17, 1, 6, 1, 17, 14], Accent::None),
        'И' | 'и' => ([17, 17, 19, 21, 25, 17, 17], Accent::None),
        'Й' | 'й' => ([10, 4, 17, 19, 21, 25, 17], Accent::None),
        'К' | 'к' => (ascii_5x7('K'), Accent::None),
        'Л' | 'л' => ([7, 9, 9, 9, 9, 9, 17], Accent::None),
        'М' | 'м' => (ascii_5x7('M'), Accent::None),
        'Н' | 'н' => (ascii_5x7('H'), Accent::None),
        'О' | 'о' => (ascii_5x7('O'), Accent::None),
        'П' | 'п' => ([31, 17, 17, 17, 17, 17, 17], Accent::None),
        'Р' | 'р' => (ascii_5x7('P'), Accent::None),
        'С' | 'с' => (ascii_5x7('C'), Accent::None),
        'Т' | 'т' => (ascii_5x7('T'), Accent::None),
        'У' | 'у' => ([17, 17, 17, 15, 1, 17, 14], Accent::None),
        'Ф' | 'ф' => ([4, 14, 21, 21, 21, 14, 4], Accent::None),
        'Х' | 'х' => (ascii_5x7('X'), Accent::None),
        'Ц' | 'ц' => ([18, 18, 18, 18, 18, 31, 1], Accent::None),
        'Ч' | 'ч' => ([17, 17, 17, 15, 1, 1, 1], Accent::None),
        'Ш' | 'ш' => ([21, 21, 21, 21, 21, 21, 31], Accent::None),
        'Щ' | 'щ' => ([21, 21, 21, 21, 21, 31, 1], Accent::None),
        'Ъ' | 'ъ' => ([24, 8, 8, 14, 9, 9, 14], Accent::None),
        'Ы' | 'ы' => ([17, 17, 17, 29, 21, 21, 29], Accent::None),
        'Ь' | 'ь' => ([16, 16, 16, 30, 17, 17, 30], Accent::None),
        'Э' | 'э' => ([14, 17, 1, 7, 1, 17, 14], Accent::None),
        'Ю' | 'ю' => ([18, 21, 21, 29, 21, 21, 18], Accent::None),
        'Я' | 'я' => ([15, 17, 17, 15, 5, 9, 17], Accent::None),'''


def font(source):
    source = replace(source, "95 + COMMON_LATIN1.len()", "95 + COMMON_LATIN1.len() + 66")
    source = replace(source, "    chars.extend_from_slice(COMMON_LATIN1);",
                     """    chars.extend_from_slice(COMMON_LATIN1);
    chars.extend(('А'..='я').chain(['Ё', 'ё']));""")
    start = "fn glyph_5x7_with_accent(ch: char) -> ([u8; 7], Accent) {\n    match ch {"
    source = replace(source, start, start + GLYPHS)
    source = replace(source, """                let arabic_font = match (tier, faces.display_arabic) {
                    (FontTier::Display, Some(f)) => match select_face(hdc, f, px_h, faces.brand) {""",
                     """                // VL Cairo has no Cyrillic. Exo 2 already covers display text.
                let alternate_face = match tier {
                    FontTier::Small | FontTier::Large if faces.brand =>
                        Some(Face { name: "Segoe UI", weight: FW_BOLD.0, italic: false }),
                    FontTier::Display => faces.display_arabic,
                    _ => None,
                };
                let alternate_font = match alternate_face {
                    Some(f) => match select_face(hdc, f, px_h, faces.brand) {""")
    source = section(source, "                    // Display-tier Arabic comes from", "                    if let Some(h) = alt {",
                     r"""                    let alt = alternate_font.filter(|_| match tier {
                        FontTier::Display => crate::arabic::is_rtl(ch) || ('\u{0660}'..='\u{0669}').contains(&ch),
                        _ => matches!(ch, 'А'..='я' | 'Ё' | 'ё'),
                    });
""")
    source = replace(source, "if let Some(h) = arabic_font {", "if let Some(h) = alternate_font {")
    return source + '''
#[cfg(test)]
#[test]
fn russian_fallback_has_distinct_letter_shapes() {
    for ch in ('А'..='я').chain(['Ё', 'ё']) {
        assert_ne!(glyph_5x7_with_accent(ch).0, glyph_5x7_with_accent('?').0);
    }
}
'''


def quad(source):
    source = section(source, "/// Atlas dimensions:", "pub const ATLAS_WIDTH:",
                     "/// R8 atlas for Latin, Cyrillic and all Arabic forms at each text size.\n")
    return replace(source, "pub const ATLAS_HEIGHT: u32 = 512;", "pub const ATLAS_HEIGHT: u32 = 1024;")


def library(source):
    source = section(source, "        // 0.15.0: 512 x 256", "        assert_eq!(ATLAS_BYTE_SIZE,",
                     "        // F5: room for Cyrillic and the existing Arabic forms at all three sizes.\n")
    source = replace(source, "assert_eq!(ATLAS_BYTE_SIZE, 256 * 1024);", "assert_eq!(ATLAS_BYTE_SIZE, 512 * 1024);")
    return source + '''
#[cfg(all(test, windows))]
#[test]
fn russian_brand_atlas_covers_all_tiers() {
    let atlas = FontAtlas::bake_brand().expect("registered overlay fonts");
    for ch in ('А'..='я').chain(['Ё', 'ё']) {
        for tier in [FontTier::Small, FontTier::Large, FontTier::Display] {
            let glyph = atlas.glyph_in_tier(tier, ch).unwrap();
            assert!(glyph.width > 0 && glyph.height > 0 && glyph.advance > 0.0);
        }
    }
}
'''


def config(source):
    source = section(source, "    /// The menus and HUD in Arabic", "    pub arabic: bool,",
                     "    /// Language for menus and the HUD. English when unset.\n")
    source = replace(source, "pub arabic: bool,", "pub language: vicelink_mp_ui::i18n::Language,")
    source = replace(source, "            arabic: false,", "            language: vicelink_mp_ui::i18n::Language::English,", 2)
    source = section(source, '                "language" => match val.trim().to_ascii_lowercase().as_str() {',
                     '                "ui_anchor" |', '''                "language" => {
                    if let Some(language) = vicelink_mp_ui::i18n::Language::parse(val) {
                        cfg.language = language;
                    }
                }
''')
    source = replace(source, "en or ar: the menus and HUD", "en, ar or ru: the menus and HUD")
    source = replace(source, 'if self.arabic { "ar" } else { "en" }', "self.language.code()")
    source = replace(source, "i18n::set_arabic(self.arabic);", "i18n::set_language(self.language);")
    return section(source, "        let ar = MpConfig { arabic: true,", "\n    }\n}",
                   r'''        for (name, code) in [("English", "en"), ("Arabic", "ar"), ("Russian", "ru")] {
            let config = MpConfig::parse_ini(&format!("[mp]\r\nlanguage = {name}\r\n"));
            let text = config.to_ini_string();
            assert!(text.contains(&format!("language = {code}")), "{text}");
            assert_eq!(MpConfig::parse_ini(&text).language.code(), code);
        }
        assert_eq!(MpConfig::parse_ini(&MpConfig::default().to_ini_string()).language.code(), "en");
        assert_eq!(MpConfig::parse_ini("language = klingon").language.code(), "en");''')


def menu(source):
    source = replace(source, 'pub const MP_PRERELEASE: &str = "";',
                     'pub const MP_PRERELEASE: &str = "-F5-ru.1";')
    source = replace(source, 'Vice Link 0.25.1', 'Vice Link 0.25.1-F5-ru.1', 7)
    source = replace(source, """                let on = index == 1;
                if self.config.arabic != on {
                    self.config.arabic = on;
                    vicelink_mp_ui::i18n::set_arabic(on);""", """                if let Some(language) = vicelink_mp_ui::i18n::Language::from_index(index)
                    && self.config.language != language
                {
                    self.config.language = language;
                    vicelink_mp_ui::i18n::set_language(language);""")
    marker = "    #[test]\n    fn keybinds_rebind_swap_cancel_and_controller_combo() {"
    source = replace(source, marker, """    #[test]
    fn language_switch_saves_only_valid_changes() {
        let mut ctrl = test_controller();
        for (index, code, changed) in [(2, "ru", true), (2, "ru", false), (9, "ru", false),
                                       (1, "ar", true), (0, "en", true)] {
            let mut fx = MenuSideEffects::default();
            ctrl.apply_action(UiAction::ChoiceChanged {
                id: "settings_language".into(), index, value: String::new(),
            }, &mut fx);
            assert_eq!(ctrl.config.language.code(), code);
            assert_eq!(fx.save_config, changed);
            assert_eq!(MpConfig::parse_ini(&ctrl.config.to_ini_string()).language.code(), code);
        }
    }

""" + marker)
    source = replace(source, "Each language names itself, so it is found in either.", "Each language names itself.")
    return replace(source, '".to_owned()], usize::from(config.arabic)),',
                   '".to_owned(), "Русский".to_owned()], config.language as usize),')


def runtime(source):
    banner = '    logger.info(format!("DLL path: {}", paths.display_load_path()));'
    source = replace(source, banner, banner + '\n    logger.info("F5 modified UI 0.25.1-F5-ru.1 · Based on GotTwoApples by TideOPL and contributors: https://github.com/TideOPL/GotTwoApples".to_string());')
    for owner in ["config", "ctrl.config"]:
        source = replace(source, f'if {owner}.arabic {{ "ar" }} else {{ "en" }}', f"{owner}.language.code()")
    return source


def previews(source):
    source = replace(source, 'let arabic = std::env::var("VICELINK_PREVIEW_LANG").is_ok_and(|l| l == "ar");',
                     '''let language = std::env::var("VICELINK_PREVIEW_LANG").ok()
        .and_then(|l| vicelink_mp_ui::i18n::Language::parse(&l)).unwrap_or_default();''')
    return replace(source, "i18n::set_arabic(arabic);", "i18n::set_language(language);")


def localize(root):
    if (not root.is_dir() or Path(git(root, "rev-parse", "--show-toplevel")).resolve() != root
            or git(root, "rev-parse", "HEAD") != REVISION):
        raise SystemExit(f"Expected a Vice Link checkout at {REVISION}")
    if git(root, "status", "--porcelain", "--untracked-files=all"):
        raise SystemExit("Expected a clean checkout, including untracked files")
    edits = {UI + "i18n.rs": overlay, UI + "font.rs": font, UI + "quad.rs": quad, UI + "lib.rs": library,
             "mp/src/config.rs": config, "mp/src/menu.rs": menu, "mp/src/runtime.rs": runtime,
             "mp/src/menu/previews.rs": previews}
    # Validate the complete transformation before writing any file.
    pending = {}
    for filename, apply in edits.items():
        path = root / filename
        if path.resolve(strict=True) != path:
            raise SystemExit(f"Refusing a redirected source: {filename}")
        original = path.read_text(encoding="utf-8")
        if not original.startswith(SPDX) or original != git(root, "show", "HEAD:" + filename) + "\n":
            raise SystemExit(f"Unexpected source or license header: {filename}")
        pending[path] = replace(apply(original), SPDX, SPDX + NOTICE)

    generated = root / UI / "ru.rs"
    if generated.exists() or generated.is_symlink():
        raise SystemExit("Refusing to overwrite an existing ru.rs")
    pending[generated] = dictionary((root / UI / "i18n.rs").read_text(encoding="utf-8"))
    for filename, contents in pending.items():
        filename.write_text(contents, encoding="utf-8", newline="\n")
    print(f"Localized Vice Link {REVISION}: 510 labels, 60 patterns. Languages: en/ar/ru.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("upstream", type=Path, help="Clean Vice Link 0.25.1 checkout")
    localize(parser.parse_args().upstream.resolve())

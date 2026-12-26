export function gameEvidenceLabel(evidence?: string | null): string {
  switch (evidence) {
    case 'manifest':
      return 'Манифест и папка';
    case 'partial':
      return 'Неполная установка';
    case 'files':
      return 'Найдены исполняемые файлы';
    case 'folder':
      return 'Только папка · кандидат';
    case 'unknown':
      return 'Состояние неизвестно';
    default:
      return 'Старый отчёт · не уточнено';
  }
}

/** A partial/inferred record is not a registered Steam shortcut candidate. */
export function maySuggestSteamShortcut(game: { launcher: string; productId?: string | null; evidence?: string | null; drive?: string | null }): boolean {
  return game.launcher.toLowerCase() === 'steam' &&
    (!game.evidence || game.evidence === 'manifest') &&
    (!game.drive || ['C:', 'D:'].includes(game.drive)) &&
    /^[1-9]\d{0,18}$/.test(game.productId || '');
}

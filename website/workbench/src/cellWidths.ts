import type { UnicodeGraphemesAddon } from "@xterm/addon-unicode-graphemes"
import type { IUnicodeVersionProvider, Terminal } from "@xterm/xterm"

/** Emoji that take two cells in RazorConsole's layout, but one in the add-on's tables. First and last code points. */
const NEWER_EMOJI: readonly (readonly [number, number])[] = [
  [0x1f6dc, 0x1f6df],
  [0x1f7f0, 0x1f7f0],
  [0x1f979, 0x1f979],
  [0x1f9cc, 0x1f9cc],
  [0x1fa75, 0x1fa77],
  [0x1fa7b, 0x1fa7c],
  [0x1fa87, 0x1fa89],
  [0x1fa8f, 0x1fa8f],
  [0x1faa9, 0x1faaf],
  [0x1fab7, 0x1fabf],
  [0x1fac3, 0x1fac6],
  [0x1face, 0x1facf],
  [0x1fad7, 0x1fadc],
  [0x1fadf, 0x1fae9],
  [0x1faf0, 0x1faf8],
]

/** An emoji that the add-on knows to take two cells. */
const KNOWN_EMOJI = 0x1f600

const VERSION = "razorconsole"

/**
 * Gives emoji two cells, as RazorConsole's layout does; by default xterm.js gives them one. The add-on measures whole
 * graphemes, such as an emoji followed by U+FE0F, and the emoji missing from its tables are measured like a known one.
 */
export function applyCellWidths(terminal: Pick<Terminal, "unicode">, addon: UnicodeGraphemesAddon): void {
  const providers: IUnicodeVersionProvider[] = []
  // The add-on only registers its providers, so this is all it needs of a terminal.
  const collector = {
    unicode: { versions: [], activeVersion: "", register: (provider: IUnicodeVersionProvider) => providers.push(provider) },
  }
  addon.activate(collector as unknown as Terminal)
  const graphemes = providers.find(provider => provider.version === collector.unicode.activeVersion)
  if (!graphemes) throw new Error("The add-on for graphemes registered no provider.")

  terminal.unicode.register({
    version: VERSION,
    wcwidth: codepoint => graphemes.wcwidth(known(codepoint)),
    charProperties: (codepoint, preceding) => graphemes.charProperties(known(codepoint), preceding),
  })
  terminal.unicode.activeVersion = VERSION
}

function known(codepoint: number): number {
  return NEWER_EMOJI.some(([first, last]) => codepoint >= first && codepoint <= last) ? KNOWN_EMOJI : codepoint
}

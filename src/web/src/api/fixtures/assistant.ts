// The invented server's AI assistant key (docs/SPEC.md 4.40): one budget's, with the server's statuses, codes and words.
// Every word is the server's own (pinned to its source by assistant.test.ts). The key is made up here and opens nothing.
import { ApiError } from '../api';
import type { AssistantKeyMade, AssistantKeyRequest, AssistantPayeesRequest, AssistantView, IsoDate } from '../types';

/** Where the household's AI assistant starts: by default off, at a public https address. */
export interface FixtureAssistantSeed {
  /** What the address this page was opened at can be used for. */
  reach?: AssistantView['reach'];
  /** A key made some days ago. */
  on?: { includePayees?: boolean; lastUsedOn?: IsoDate | null };
}

const ADDRESSES: Record<AssistantView['reach'], [string, string]> = {
  internet: ['https://budget.example.net/mcp', "Claude's website and apps connect over the internet, so this address must work away from home."],
  network: ['http://192.168.1.20:8080/mcp', "This address only works on your own network, so Claude's website and apps can't use it. Claude Code on a computer at home can."],
  computer: ['http://127.0.0.1:5080/mcp', "This address only works on this computer, so Claude's website and apps can't use it. Claude Code on this computer can."],
  http: ['http://budget.example.net/mcp', "Claude's website and apps need an HTTPS address with no port number, so they can't use this one."],
};
const ADMIN_ONLY = 'Only an administrator can manage the AI assistant.';
const CHANGED = 'This was changed while you were looking at it. Nothing was saved.';
// The page never sends what these two refuse.
const PAYEES_REQUIRED = 'includePayees is required: true or false.';
const PAYEES_REFUSED = 'includePayees is not taken with replaces: a new key reads what the old one could.';

interface Deps {
  seed: FixtureAssistantSeed;
  isAdmin: () => boolean;
  /** The signed-in person's name, as the one who makes the key. */
  maker: () => string;
  today: IsoDate;
  newId: (prefix: string) => string;
  requireFresh: (currentPassword: string | undefined) => void;
}

export function fixtureAssistant({ seed, isAdmin, maker, today, newId, requireFresh }: Deps) {
  type Stored = { keyId: string; includePayees: boolean; madeOn: IsoDate; madeBy: string; lastUsedOn: IsoDate | null };
  let key: Stored | null = seed.on
    ? { keyId: newId('ak'), includePayees: seed.on.includePayees ?? false, madeOn: '2026-12-01', madeBy: 'Alex', lastUsedOn: seed.on.lastUsedOn ?? null } : null;
  const view = (): AssistantView => {
    const reach = seed.reach ?? 'internet';
    const [address, addressWords] = ADDRESSES[reach];
    return {
      address, addressWords, reach,
      ...(key ?? { keyId: null, includePayees: false, madeOn: null, madeBy: null, lastUsedOn: null }),
    };
  };
  const requireAdmin = () => { if (!isAdmin()) throw new ApiError(403, ADMIN_ONLY); };
  const changed = () => new ApiError(409, CHANGED, null, 'assistant_changed');
  return {
    view(): AssistantView { requireAdmin(); return view(); },
    make(body: AssistantKeyRequest): AssistantKeyMade {
      requireAdmin();
      if (body.replaces !== (key?.keyId ?? null)) throw changed();
      if (body.replaces === null && body.includePayees === undefined) throw new ApiError(400, PAYEES_REQUIRED);
      if (body.replaces !== null && body.includePayees !== undefined) throw new ApiError(400, PAYEES_REFUSED);
      requireFresh(body.currentPassword);
      key = { keyId: newId('ak'), includePayees: key?.includePayees ?? body.includePayees ?? false, madeOn: today, madeBy: maker(), lastUsedOn: null };
      return { key: `sample_${key.keyId}_opens_nothing_0123456789abcdefghij`, assistant: view() };
    },
    setPayees(body: AssistantPayeesRequest): AssistantView {
      requireAdmin();
      if (key === null || body.keyId !== key.keyId) throw changed();
      if (body.includePayees && !key.includePayees) requireFresh(body.currentPassword);
      key.includePayees = body.includePayees;
      return view();
    },
    turnOff(): void { requireAdmin(); key = null; },
  };
}

// The invented server's AI assistant key (docs/SPEC.md 4.40): one budget's, with the server's statuses, codes and words.
// Every word is the server's own (pinned to its source by assistant.test.ts). The key is made up here and opens nothing.
import { ApiError } from '../api';
import type { AssistantChangesRequest, AssistantKeyMade, AssistantKeyRequest, AssistantPayeesRequest, AssistantView, IsoDate } from '../types';

/** Where the household's AI assistant starts: by default off, at a public https address. */
export interface FixtureAssistantSeed {
  /** What the address this page was opened at can be used for. */
  reach?: AssistantView['reach'];
  /** A key made some days ago. */
  on?: { includePayees?: boolean; mayChange?: boolean; lastUsedOn?: IsoDate | null };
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
// SPEC 4.42: letting it categorise and approve needs payees. The first is said on the page; the page never sends the other two.
export const ASSISTANT_NEEDS_PAYEES = 'The assistant can categorise and approve only while it reads payees and notes. Include them first.';
const CHANGE_REQUIRED = 'mayChange is required: true or false.';
const CHANGE_NEEDS_PAYEES = 'mayChange needs includePayees: the assistant categorises from payees and notes.';
const CHANGE_REFUSED = 'mayChange is not taken with replaces: a new key may do what the old one could.';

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
  type Stored = { keyId: string; includePayees: boolean; mayChange: boolean; madeOn: IsoDate; madeBy: string; lastUsedOn: IsoDate | null };
  let key: Stored | null = seed.on
    ? { keyId: newId('ak'), includePayees: seed.on.includePayees ?? false, mayChange: (seed.on.includePayees ?? false) && (seed.on.mayChange ?? false),
      madeOn: '2026-12-01', madeBy: 'Alex', lastUsedOn: seed.on.lastUsedOn ?? null } : null;
  const view = (): AssistantView => {
    const reach = seed.reach ?? 'internet';
    const [address, addressWords] = ADDRESSES[reach];
    return {
      address, addressWords, reach,
      ...(key ?? { keyId: null, includePayees: false, mayChange: false, madeOn: null, madeBy: null, lastUsedOn: null }),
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
      // mayChange is taken exactly when includePayees is (SPEC 4.42).
      // In the server's order (AssistantEndpoints.MakeAsync).
      if (body.replaces === null && body.mayChange === undefined) throw new ApiError(400, CHANGE_REQUIRED);
      if (body.replaces !== null && body.mayChange !== undefined) throw new ApiError(400, CHANGE_REFUSED);
      if (body.mayChange && !body.includePayees) throw new ApiError(400, CHANGE_NEEDS_PAYEES);
      requireFresh(body.currentPassword);
      key = key
        ? { keyId: newId('ak'), includePayees: key.includePayees, mayChange: key.mayChange, madeOn: today, madeBy: maker(), lastUsedOn: null }
        : { keyId: newId('ak'), includePayees: body.includePayees ?? false, mayChange: body.mayChange ?? false, madeOn: today, madeBy: maker(), lastUsedOn: null };
      return { key: `sample_${key.keyId}_opens_nothing_0123456789abcdefghij`, assistant: view() };
    },
    setPayees(body: AssistantPayeesRequest): AssistantView {
      requireAdmin();
      if (key === null || body.keyId !== key.keyId) throw changed();
      if (body.includePayees && !key.includePayees) requireFresh(body.currentPassword);
      key.includePayees = body.includePayees;
      // Turning payees off turns this off in the same save (SPEC 4.42).
      if (!body.includePayees) key.mayChange = false;
      return view();
    },
    setChanges(body: AssistantChangesRequest): AssistantView {
      requireAdmin();
      if (key === null || body.keyId !== key.keyId) throw changed();
      if (body.mayChange && !key.includePayees) throw new ApiError(409, ASSISTANT_NEEDS_PAYEES, null, 'assistant_needs_payees');
      if (body.mayChange && !key.mayChange) requireFresh(body.currentPassword);
      key.mayChange = body.mayChange;
      return view();
    },
    turnOff(): void { requireAdmin(); key = null; },
  };
}

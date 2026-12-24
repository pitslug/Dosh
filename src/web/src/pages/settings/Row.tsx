import type { ReactNode } from 'react';

/** One labelled row of a person's panel. */
export function Row({ label, children }: { label: string; children: ReactNode }) {
  return <div className="prow"><span className="lbl">{label}</span><div>{children}</div></div>;
}

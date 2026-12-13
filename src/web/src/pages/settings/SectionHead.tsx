import type { ReactNode, RefObject } from 'react';
import type { Me } from '../../api/types';
import type { SettingsSection } from '../../settings/logic';

/** What every section gets: who is signed in, its heading (focused when the section changes) and any notice a round trip brought back. */
export interface SectionProps {
  me: Me;
  titleRef: RefObject<HTMLHeadingElement>;
  notice: string;
  go: (section: SettingsSection) => void;
}

/**
 * A section's heading and introduction, with the round trip's notice under it and an optional button beside it. `tip` (an
 * `InfoTip`) sits in the heading, after its words; an empty `intro` draws no paragraph.
 */
export function SectionHead({ title, intro, titleRef, notice, action, tip }: {
  title: string; intro: string; titleRef: RefObject<HTMLHeadingElement>; notice: string; action?: ReactNode; tip?: ReactNode;
}) {
  const text = (
    <>
      <h1 id="sec-title" tabIndex={-1} ref={titleRef}>{title}{tip && <> {tip}</>}</h1>
      {intro && <p>{intro}</p>}
      {notice && <p className="err" role="alert" style={{ marginTop: 8 }}>{notice}</p>}
    </>
  );
  return action ? <div className="sechead withbtn"><div>{text}</div>{action}</div> : <div className="sechead">{text}</div>;
}

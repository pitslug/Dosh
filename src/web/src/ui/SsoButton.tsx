import type { ButtonHTMLAttributes, ReactNode } from 'react';

/**
 * The single sign-on button's icon (SPEC 4.1c): 20 px before the label, with an empty `alt` because the label already
 * names the button. Shown only on single sign-on buttons, and only through an `img`, where an uploaded image runs no script.
 */
export function SsoIcon({ url }: { url: string | null | undefined }) {
  return url ? <img className="ssoicon" src={url} alt="" width={20} height={20} /> : null;
}

/** The `btn` classes for a single sign-on button: `.sso` lays out the icon, so a button with no icon is as it was. */
const ssoButtonClass = (variant: string, iconUrl: string | null | undefined): string =>
  `btn ${variant}${iconUrl ? ' sso' : ''}`;

type Props = Omit<ButtonHTMLAttributes<HTMLButtonElement>, 'className' | 'type'> & {
  /** The rest of the button's classes after `btn`, for example `blue` or `ghost sm`. */
  variant: string;
  iconUrl: string | null | undefined;
  children: ReactNode;
};

/**
 * Every single sign-on button (sign-in, the invite page and Connect in Settings) is this one component, so the icon
 * cannot appear on one and not another.
 */
export function SsoButton({ variant, iconUrl, children, ...rest }: Props) {
  return (
    <button type="button" className={ssoButtonClass(variant, iconUrl)} {...rest}>
      <SsoIcon url={iconUrl} />
      {children}
    </button>
  );
}

/** A look-alike of the button for a preview in Settings: the same classes and icon, but not a control. */
export function SsoButtonPreview({ variant, iconUrl, children }: { variant: string; iconUrl: string | null | undefined; children: ReactNode }) {
  return (
    <span className={ssoButtonClass(variant, iconUrl)} aria-hidden="true">
      <SsoIcon url={iconUrl} />
      {children}
    </span>
  );
}

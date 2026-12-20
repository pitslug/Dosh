/**
 * The names that tie an installed app to its signing key and to the server's handover (docs/SPEC.md 4.41). They can never
 * change once an app is released: Android would treat the app as another one, and the server sends sign-ins to this address.
 * app.json holds the same name twice (`scheme` and `android.package`); handover.test.ts compares them, and the server's own copy.
 */
export const APP_ID = 'io.github.pitslug.dosh';
/** Where the server sends the phone's browser once the person has signed in at their provider. */
export const SIGNED_IN_ADDRESS = `${APP_ID}://signed-in`;

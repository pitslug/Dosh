package budgeting.archivecheck

import android.content.Context
import android.content.pm.PackageInfo
import android.content.pm.PackageManager
import android.content.pm.Signature
import android.net.Uri
import expo.modules.kotlin.exception.Exceptions
import expo.modules.kotlin.modules.Module
import expo.modules.kotlin.modules.ModuleDefinition
import java.security.MessageDigest

/**
 * What Android says of an app (docs/SPEC.md 4.41, Update): its package name, the certificates that sign it now, and, for one
 * signer, the keys it proves it took over from, each as SHA-256 in hex. The app compares a downloaded file with itself before
 * it opens the installer; this only reports, it decides nothing.
 */
class ArchiveCheckModule : Module() {
  private val context: Context
    get() = appContext.reactContext ?: throw Exceptions.ReactContextLost()

  override fun definition() = ModuleDefinition {
    Name("ArchiveCheck")

    // A file the phone cannot read as an app answers null.
    AsyncFunction("archive") { uri: String -> archive(uri) }
    AsyncFunction("self") { self() }
  }

  private fun archive(uri: String): Map<String, Any>? {
    val path = Uri.parse(uri).path ?: return null
    return context.packageManager.getPackageArchiveInfo(path, FLAGS)?.let(::describe)
  }

  private fun self(): Map<String, Any> =
    describe(context.packageManager.getPackageInfo(context.packageName, FLAGS))

  private fun describe(info: PackageInfo): Map<String, Any> {
    // The certificates that sign the contents now, and the keys a rotated one proves it took over from. The app installs only
    // on Android 10 and later (plugins/minSdk.js), where an archive's signers are read with GET_SIGNING_CERTIFICATES alone.
    val signing = info.signingInfo
    val now: Array<Signature>? = signing?.apkContentsSigners
    val history: Array<Signature>? = if (signing != null && !signing.hasMultipleSigners()) signing.signingCertificateHistory else null
    return mapOf(
      "packageName" to info.packageName,
      "certificates" to (now ?: emptyArray()).map { sha256(it.toByteArray()) },
      "history" to (history ?: emptyArray()).map { sha256(it.toByteArray()) },
    )
  }

  private fun sha256(bytes: ByteArray): String =
    MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }

  private companion object {
    const val FLAGS = PackageManager.GET_SIGNING_CERTIFICATES
  }
}

package budgeting.archivecheck

import android.content.Context
import android.content.pm.PackageInfo
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import expo.modules.kotlin.exception.Exceptions
import expo.modules.kotlin.modules.Module
import expo.modules.kotlin.modules.ModuleDefinition
import java.security.MessageDigest

/**
 * What Android says of an app (docs/SPEC.md 4.41, Update): its package name and the certificates that sign it, each as SHA-256
 * in hex. The app compares a downloaded file with itself before it opens the installer; this only reports, it decides nothing.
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

  @Suppress("DEPRECATION")
  private fun archive(uri: String): Map<String, Any>? {
    val path = Uri.parse(uri).path ?: return null
    return context.packageManager.getPackageArchiveInfo(path, FLAGS)?.let(::describe)
  }

  @Suppress("DEPRECATION")
  private fun self(): Map<String, Any> =
    describe(context.packageManager.getPackageInfo(context.packageName, FLAGS))

  @Suppress("DEPRECATION")
  private fun describe(info: PackageInfo): Map<String, Any> {
    // From Android 9 the certificates that sign the contents now, without those a rotated key was proven from; before it, the
    // signatures, which on those versions are the same thing.
    val signers = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) info.signingInfo?.apkContentsSigners else info.signatures
    return mapOf(
      "packageName" to info.packageName,
      "certificates" to (signers ?: emptyArray()).map { sha256(it.toByteArray()) },
    )
  }

  private fun sha256(bytes: ByteArray): String =
    MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }

  private companion object {
    @Suppress("DEPRECATION")
    val FLAGS = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) PackageManager.GET_SIGNING_CERTIFICATES else PackageManager.GET_SIGNATURES
  }
}

package com.voxclick

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Bundle
import android.util.Log
import android.widget.Toast
import androidx.appcompat.app.AppCompatActivity
import androidx.core.app.ActivityCompat
import androidx.core.content.ContextCompat
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.emit
import kotlinx.coroutines.launch
import org.json.JSONObject
import java.net.URL
import java.util.concurrent.CompletionException

const val REQUEST_PERMISSION_INTERNET = 1
const val REQUEST_PERMISSION_NETWORK_STATE = 2

class MainActivity : AppCompatActivity() {

    private var phoneWebSocket: java.net.WebSocket? = null
    private var currentToken: String? = null
    private val commandMutex = java.util.concurrent.locks.ReentrantLock(true)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)

        // Check and request permissions
        val hasInternet = ContextCompat.checkSelfPermission(this, Manifest.permission.INTERNET) == PackageManager.PERMISSION_GRANTED
        val hasNetworkState = ContextCompat.checkSelfPermission(this, Manifest.permission.ACCESS_NETWORK_STATE) == PackageManager.PERMISSION_GRANTED

        if (!hasInternet) {
            ActivityCompat.requestPermissions(this, arrayOf(Manifest.permission.INTERNET), REQUEST_PERMISSION_INTERNET)
        }
        if (!hasNetworkState) {
            ActivityCompat.requestPermissions(this, arrayOf(Manifest.permission.ACCESS_NETWORK_STATE), REQUEST_PERMISSION_NETWORK_STATE)
        }

        connectToBrain()
    }

    private fun connectToBrain() {
        // Get the brain's address from the paired session
        // The pairing URL is: ws://<lan>:<port>/phone/session?token=...
        // We'll try localhost first since this runs on the same machine as the brain
        val baseUrl = "http://127.0.0.1"  // TODO: Get from config/settings
        val token = loadToken()  // TODO: Load persisted token

        if (token.isNullOrEmpty()) {
            Toast.makeText(this, "No paired phone token found", Toast.LENGTH_LONG).show()
            return
        }

        currentToken = token
        connectWebSocket(baseUrl, token)
    }

    private fun loadToken(): String {
        // Load the persisted token from phone.json
        // TODO: Use proper file storage (SharedPreferences or file)
        return ""  // Placeholder
    }

    private fun connectWebSocket(baseUrl: String, token: String) {
        // The WS URL is ws://host:port/phone/session?token=...
        try {
            val wsUrl = "ws://127.0.0.1:getBrainPort()/phone/session?token=${java.net.URLEncoder.encode(token, "UTF-8")}"
            Log.d("PhoneHub", "Connecting to WebSocket: $wsUrl")
            // TODO: Use a proper WebSocket client
        } catch (e: Exception) {
            Log.e("PhoneHub", "WebSocket connection error", e)
        }
    }

    private fun getBrainPort(): Int {
        // TODO: Read from config or use default
        return 8765  // Default from phone.py default port
    }

    // Handle phone commands from the brain
    fun handlePhoneCommand(msg: String) {
        try {
            val json = JSONObject(msg)
            val kind = json.getString("type")

            when (kind) {
                "phone.paired" -> {
                    // Phone successfully paired, show history
                    val history = json.getJSONArray("history")
                    // TODO: Display pairing confirmation
                    Log.d("PhoneHub", "Phone paired, history: $history")
                }
                "phone.command" -> {
                    // Receive a command from the PC brain
                    val id = json.getString("id")
                    val action = json.getString("action")
                    val target = json.getString("target")
                    val raw = json.optString("raw", "")

                    runOnUiThread {
                        executeCommand(action, target, raw, id)
                    }
                }
                "phone.result" -> {
                    // Receive a result from the phone
                    val id = json.getString("id")
                    val ok = json.getBoolean("ok")
                    val error = json.optString("error", "")

                    runOnUiThread {
                        onCommandResult(id, ok, error)
                    }
                }
                "phone.request" -> {
                    // A request typed on the phone
                    val text = json.getString("text")
                    // TODO: Forward to brain
                    Log.d("PhoneHub", "Phone request: $text")
                }
            }
        } catch (e: Exception) {
            Log.e("PhoneHub", "Error handling phone message", e)
        }
    }

    private fun executeCommand(action: String, target: String, raw: String, commandId: String) {
        when (action) {
            "open_app" -> {
                // Open the app specified by target
                val intent = Intent(Intent.ACTION_VIEW)
                intent.data = android.net.Uri.parse("vnd.android.cursor.item/package:$target")
                if (intent.resolveActivity(getPackageManager()) != null) {
                    startActivity(intent)
                    acknowledgeCommand(commandId, true, null)
                } else {
                    acknowledgeCommand(commandId, false, "No app found for: $target")
                }
            }
            "open_url" -> {
                val intent = Intent(Intent.ACTION_VIEW)
                intent.data = android.net.Uri.parse(target)
                if (intent.resolveActivity(getPackageManager()) != null) {
                    startActivity(intent)
                    acknowledgeCommand(commandId, true, null)
                } else {
                    acknowledgeCommand(commandId, false, "No browser found for: $target")
                }
            }
            "share" -> {
                // Share the target text
                try {
                    val sendIntent = Intent.createChooser(
                        Intent().apply {
                            action = Intent.ACTION_SEND
                            putExtra(Intent.EXTRA_TEXT, target)
                        },
                        getString(R.string.choose_app)
                    )
                    startActivity(sendIntent)
                    acknowledgeCommand(commandId, true, null)
                } catch (e: Exception) {
                    acknowledgeCommand(commandId, false, e.message ?: "share failed")
                }
            }
            "notify" -> {
                // Show a local notification
                val builder = android.app.Notification.Builder(this, "voxclick.default")
                    .setContentTitle("VoxClick Notification")
                    .setContentText(target)
                    .setSmallIcon(R.drawable.ic_notification)
                builder.getNotificationManager().notify(0, builder.build())
                acknowledgeCommand(commandId, true, null)
            }
            "command" -> {
                // Generic command - just acknowledge
                acknowledgeCommand(commandId, true, null)
            }
            else -> {
                acknowledgeCommand(commandId, false, "Unknown action: $action")
            }
        }
    }

    private fun acknowledgeCommand(commandId: String, ok: Boolean, error: String?) {
        // Send result back to the brain
        try {
            val json = JSONObject().apply {
                put("id", commandId)
                put("ok", ok)
                put("error", error ?: "")
            }
            sendToBrain(json.toString())
        } catch (e: Exception) {
            Log.e("PhoneHub", "Failed to acknowledge command", e)
        }
    }

    private fun sendToBrain(message: String) {
        // Send message to the brain via WebSocket
        phoneWebSocket?.send(message)
    }

    private fun onCommandResult(commandId: String, ok: Boolean, error: String?) {
        // Tell the brain the command completed
        val json = JSONObject().apply {
            put("id", commandId)
            put("ok", ok)
            put("error", error ?: "")
        }
        sendToBrain(json.toString())
    }
}
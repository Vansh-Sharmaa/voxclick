package com.voxclick;

import android.Manifest;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.os.Bundle;
import android.util.Log;
import android.widget.Toast;
import androidx.appcompat.app.AppCompatActivity;
import androidx.core.app.ActivityCompat;
import androidx.core.content.ContextCompat;
import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

public class MainActivity extends AppCompatActivity {

    private static final int REQUEST_PERMISSION_INTERNET = 1;
    private static final int REQUEST_PERMISSION_NETWORK_STATE = 2;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        setContentView(R.layout.activity_main);

        boolean hasInternet = ContextCompat.checkSelfPermission(this, Manifest.permission.INTERNET) == PackageManager.PERMISSION_GRANTED;
        boolean hasNetworkState = ContextCompat.checkSelfPermission(this, Manifest.permission.ACCESS_NETWORK_STATE) == PackageManager.PERMISSION_GRANTED;

        if (!hasInternet) {
            ActivityCompat.requestPermissions(this, new String[]{Manifest.permission.INTERNET}, REQUEST_PERMISSION_INTERNET);
        }
        if (!hasNetworkState) {
            ActivityCompat.requestPermissions(this, new String[]{Manifest.permission.ACCESS_NETWORK_STATE}, REQUEST_PERMISSION_NETWORK_STATE);
        }

        connectToBrain();
    }

    private void connectToBrain() {
        String baseUrl = "http://127.0.0.1";
        String token = loadToken();

        if (token == null || token.isEmpty()) {
            Toast.makeText(this, "No paired phone token found", Toast.LENGTH_LONG).show();
            return;
        }

        connectWebSocket(baseUrl, token);
    }

    private String loadToken() {
        // Load the persisted token from phone.json
        // TODO: Use proper file storage (SharedPreferences or file)
        return "";
    }

    private void connectWebSocket(String baseUrl, String token) {
        // The WS URL is ws://host:port/phone/session?token=...
        try {
            String encodedToken = java.net.URLEncoder.encode(token, "UTF-8");
            String wsUrl = "ws://127.0.0.1:getBrainPort()/phone/session?token=" + encodedToken;
            Log.d("PhoneHub", "Connecting to WebSocket: " + wsUrl);
            // TODO: Initialize WebSocket client (e.g., using Okio or Java-WebSocket library)
        } catch (Exception e) {
            Log.e("PhoneHub", "WebSocket connection error", e);
        }
    }

    private int getBrainPort() {
        // TODO: Read from config or use default
        return 8765;  // Default from phone.py default port
    }

    // Handle phone commands from the brain
    public void handlePhoneCommand(String msg) {
        try {
            JSONObject json = new JSONObject(msg);
            String kind;

            try {
                kind = json.getString("type");
            } catch (JSONException e) {
                Log.e("PhoneHub", "Message missing 'type' field", e);
                return;
            }

            switch (kind) {
                case "phone.paired":
                    // Phone successfully paired, show history
                    try {
                        JSONArray history = json.getJSONArray("history");
                        Log.d("PhoneHub", "Phone paired, history: " + history.toString());
                    } catch (JSONException e) {
                        Log.e("PhoneHub", "phone.paired missing 'history'", e);
                    }
                    break;
                case "phone.command":
                    // Receive a command from the PC brain
                    try {
                        String id = json.getString("id");
                        String action = json.getString("action");
                        String target = json.getString("target");
                        String raw = json.optString("raw", "");

                        executeCommand(action, target, raw, id);
                    } catch (JSONException e) {
                        Log.e("PhoneHub", "phone.command missing required fields", e);
                    }
                    break;
                case "phone.result":
                    // Receive a result from the phone
                    try {
                        String id2 = json.getString("id");
                        boolean ok = json.getBoolean("ok");
                        String error = json.optString("error", "");

                        onCommandResult(id2, ok, error);
                    } catch (JSONException e) {
                        Log.e("PhoneHub", "phone.result missing fields", e);
                    }
                    break;
                case "phone.request":
                    // A request typed on the phone
                    try {
                        String text = json.getString("text");
                        Log.d("PhoneHub", "Phone request: " + text);
                    } catch (JSONException e) {
                        Log.e("PhoneHub", "phone.request missing 'text'", e);
                    }
                    break;
                default:
                    Log.w("PhoneHub", "Unknown phone message type: " + kind);
                    break;
            }
        } catch (JSONException e) {
            Log.e("PhoneHub", "Invalid JSON from phone: " + msg, e);
        }
    }

    private void executeCommand(String action, String target, String raw, String commandId) {
        switch (action) {
            case "open_app":
                // Open the app specified by target
                Intent intent = new Intent(Intent.ACTION_VIEW);
                intent.setData(android.net.Uri.parse("vnd.android.cursor.item/package:" + target));
                if (intent.resolveActivity(getPackageManager()) != null) {
                    startActivity(intent);
                    acknowledgeCommand(commandId, true, null);
                } else {
                    acknowledgeCommand(commandId, false, "No app found for: " + target);
                }
                break;
            case "open_url":
                Intent urlIntent = new Intent(Intent.ACTION_VIEW);
                urlIntent.setData(android.net.Uri.parse(target));
                if (urlIntent.resolveActivity(getPackageManager()) != null) {
                    startActivity(urlIntent);
                    acknowledgeCommand(commandId, true, null);
                } else {
                    acknowledgeCommand(commandId, false, "No browser found for: " + target);
                }
                break;
            case "share":
                // Share the target text
                try {
                    Intent sendIntent = new Intent(Intent.ACTION_SEND);
                    sendIntent.setType("text/plain");
                    sendIntent.putExtra(Intent.EXTRA_TEXT, target);
                    startActivity(Intent.createChooser(sendIntent, getString(R.string.choose_app)));
                    acknowledgeCommand(commandId, true, null);
                } catch (Exception e) {
                    acknowledgeCommand(commandId, false, e.getMessage() != null ? e.getMessage() : "share failed");
                }
                break;
            case "notify":
                // Show a local notification
                android.app.Notification.Builder builder = new android.app.Notification.Builder(this, "voxclick.default")
                    .setContentTitle("VoxClick Notification")
                    .setContentText(target)
                    .setSmallIcon(R.drawable.ic_notification);
                builder.getNotificationManager().notify(0, builder.build());
                acknowledgeCommand(commandId, true, null);
                break;
            case "command":
                // Generic command - just acknowledge
                acknowledgeCommand(commandId, true, null);
                break;
            default:
                acknowledgeCommand(commandId, false, "Unknown action: " + action);
                break;
        }
    }

    private void acknowledgeCommand(String commandId, boolean ok, String error) {
        // Send result back to the brain
        try {
            JSONObject json = new JSONObject();
            json.put("id", commandId);
            json.put("ok", ok);
            json.put("error", error != null ? error : "");
            sendToBrain(json.toString());
        } catch (Exception e) {
            Log.e("PhoneHub", "Failed to acknowledge command", e);
        }
    }

    private void sendToBrain(String message) {
        // Send message to the brain via WebSocket
        // phoneWebSocket would be a field; for now just log
        Log.d("PhoneHub", "Sending to brain: " + message);
    }

    private void onCommandResult(String commandId, boolean ok, String error) {
        // Tell the brain the command completed
        try {
            JSONObject json = new JSONObject();
            json.put("id", commandId);
            json.put("ok", ok);
            json.put("error", error != null ? error : "");
            sendToBrain(json.toString());
        } catch (Exception e) {
            Log.e("PhoneHub", "Failed to report command result", e);
        }
    }
}
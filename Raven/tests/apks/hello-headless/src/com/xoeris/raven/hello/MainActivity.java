package com.xoeris.raven.hello;

import android.app.Activity;
import android.content.SharedPreferences;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.util.Log;

import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.nio.charset.StandardCharsets;

public class MainActivity extends Activity {
    private static final String TAG = "HelloHeadless";

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        Log.i(TAG, "onCreate called for package=" + getPackageName());

        // 1. SharedPreferences persistence
        SharedPreferences prefs = getSharedPreferences("raven_state", MODE_PRIVATE);
        int count = prefs.getInt("launch_count", 0) + 1;
        prefs.edit().putInt("launch_count", count).putString("greeting", "Hello from RAVEN").commit();
        Log.i(TAG, "SharedPreferences launch_count=" + prefs.getInt("launch_count", -1)
                + " greeting=" + prefs.getString("greeting", ""));

        // 2. Private app file I/O
        try {
            String payload = "RAVEN file I/O ok (run #" + count + ")";
            FileOutputStream fos = openFileOutput("hello.txt", MODE_PRIVATE);
            fos.write(payload.getBytes(StandardCharsets.UTF_8));
            fos.close();

            FileInputStream fis = openFileInput("hello.txt");
            byte[] buf = new byte[128];
            int n = fis.read(buf);
            fis.close();
            String readBack = new String(buf, 0, n, StandardCharsets.UTF_8);
            Log.i(TAG, "FileIO readback=" + readBack);
        } catch (Exception e) {
            Log.e(TAG, "FileIO failed", e);
        }

        // 3. Handler timer on main Looper
        Handler handler = new Handler(Looper.getMainLooper());
        handler.postDelayed(new Runnable() {
            @Override
            public void run() {
                Log.i(TAG, "Handler delayed timer fired!");
                finish();
            }
        }, 50);
    }

    @Override
    protected void onDestroy() {
        super.onDestroy();
        Log.i(TAG, "onDestroy called cleanly");
    }
}

package com.xoeris.raven.helloui;

import android.app.Activity;
import android.os.Bundle;
import android.util.Log;
import android.view.View;
import android.widget.Button;
import android.widget.TextView;

public class MainActivity extends Activity {
    private static final String TAG = "HelloUI";
    private int clicks = 0;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        setContentView(R.layout.activity_main);

        final TextView status = (TextView) findViewById(R.id.status_text);
        final Button btn = (Button) findViewById(R.id.action_button);
        Log.i(TAG, "Inflated layout: initial status='" + status.getText() + "' button='" + btn.getText() + "'");

        btn.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                clicks = clicks + 1;
                String next = "Clicks: " + clicks;
                status.setText(next);
                Log.i(TAG, "Button clicked -> " + next);
            }
        });
    }
}

package com.xoeris.raven.runtime;

import android.view.View;
import android.view.ViewGroup;

/** Stacked layout: every child is measured against the whole box and placed by its gravity and margins. */
public final class FrameBox {
    private FrameBox() {}

    /** Gravity of one child, or -1 for the default (top left). */
    public interface ChildGravity {
        int of(ViewGroup.LayoutParams params);
    }

    /** Measures the children and returns the {width, height} the box wants. */
    public static int[] measure(ViewGroup box, int widthSpec, int heightSpec) {
        int horizontal = box.getPaddingLeft() + box.getPaddingRight();
        int vertical = box.getPaddingTop() + box.getPaddingBottom();
        int width = 0, height = 0;
        for (int i = 0; i < box.getChildCount(); i++) {
            View child = box.getChildAt(i);
            if (child.getVisibility() == View.GONE) continue;
            measureChild(child, widthSpec, heightSpec, horizontal, vertical);
            ViewGroup.MarginLayoutParams margins = margins(child);
            width = Math.max(width, child.getMeasuredWidth() + margins.leftMargin + margins.rightMargin);
            height = Math.max(height, child.getMeasuredHeight() + margins.topMargin + margins.bottomMargin);
        }
        int[] size = {View.resolveSize(width + horizontal, widthSpec), View.resolveSize(height + vertical, heightSpec)};

        // Children that fill a box which sized itself to its content are measured again against that size.
        int exactWidth = View.MeasureSpec.makeMeasureSpec(size[0], View.MeasureSpec.EXACTLY);
        int exactHeight = View.MeasureSpec.makeMeasureSpec(size[1], View.MeasureSpec.EXACTLY);
        for (int i = 0; i < box.getChildCount(); i++) {
            View child = box.getChildAt(i);
            ViewGroup.LayoutParams params = child.getLayoutParams();
            if (child.getVisibility() == View.GONE || params == null) continue;
            if (params.width == ViewGroup.LayoutParams.MATCH_PARENT || params.height == ViewGroup.LayoutParams.MATCH_PARENT) {
                measureChild(child, exactWidth, exactHeight, horizontal, vertical);
            }
        }
        return size;
    }

    private static void measureChild(View child, int widthSpec, int heightSpec, int horizontal, int vertical) {
        ViewGroup.LayoutParams params = child.getLayoutParams();
        ViewGroup.MarginLayoutParams margins = margins(child);
        int wrap = ViewGroup.LayoutParams.WRAP_CONTENT;
        child.measure(
                ViewGroup.getChildMeasureSpec(widthSpec, horizontal + margins.leftMargin + margins.rightMargin, params == null ? wrap : params.width),
                ViewGroup.getChildMeasureSpec(heightSpec, vertical + margins.topMargin + margins.bottomMargin, params == null ? wrap : params.height));
    }

    public static void layout(ViewGroup box, int width, int height, ChildGravity gravities) {
        for (int i = 0; i < box.getChildCount(); i++) {
            View child = box.getChildAt(i);
            if (child.getVisibility() == View.GONE) continue;
            ViewGroup.MarginLayoutParams margins = margins(child);
            int gravity = child.getLayoutParams() == null ? -1 : gravities.of(child.getLayoutParams());
            if (gravity < 0) gravity = 0x33; // top | left
            int w = child.getMeasuredWidth(), h = child.getMeasuredHeight();

            int x = box.getPaddingLeft() + margins.leftMargin;
            int horizontal = gravity & 0x07;
            if (horizontal == 0x01) x += (width - box.getPaddingLeft() - box.getPaddingRight() - margins.leftMargin - margins.rightMargin - w) / 2;
            else if (horizontal == 0x05) x = width - box.getPaddingRight() - margins.rightMargin - w;

            int y = box.getPaddingTop() + margins.topMargin;
            int vertical = gravity & 0x70;
            if (vertical == 0x10) y += (height - box.getPaddingTop() - box.getPaddingBottom() - margins.topMargin - margins.bottomMargin - h) / 2;
            else if (vertical == 0x50) y = height - box.getPaddingBottom() - margins.bottomMargin - h;

            child.layout(x, y, x + w, y + h);
        }
    }

    private static ViewGroup.MarginLayoutParams margins(View child) {
        ViewGroup.LayoutParams params = child.getLayoutParams();
        return params instanceof ViewGroup.MarginLayoutParams
                ? (ViewGroup.MarginLayoutParams) params : new ViewGroup.MarginLayoutParams(0, 0);
    }
}

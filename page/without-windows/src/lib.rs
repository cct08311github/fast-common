//! Stands in for gdi32 and user32 where PDFium runs in the container.
//!
//! PDFium asks for both libraries when it is loaded, but they need the calls for windows that are taken away there. It
//! uses them to print, which the calling program does itself, and to look for fonts, which it is given in another way.
//! This library is put next to PDFium under both names and loaded first; Windows then takes it for the real ones.
#![allow(non_snake_case)]

/// Every function fails: 0 is no object, no size and no success. With the calling convention of 64-bit Windows the
/// caller cleans up, so the arguments need not be known.
macro_rules! fail {
    ($($name:ident)*) => { $(#[no_mangle] pub extern "system" fn $name() -> usize { 0 })* };
}

#[cfg(target_pointer_width = "32")]
compile_error!("only for 64-bit Windows");

// From gdi32.
fail! {
    BeginPath BitBlt CloseFigure CreateBitmap CreateCompatibleBitmap CreateCompatibleDC CreateFontA
    CreateFontIndirectA CreatePen CreateRectRgn CreateSolidBrush DeleteDC DeleteObject EndPath
    EnumFontFamiliesExA ExtCreatePen ExtEscape FillPath GdiComment GetCharWidthW GetClipBox GetClipRgn GetDIBits
    GetDeviceCaps GetFontData GetObjectType GetObjectW GetOutlineTextMetricsW GetRegionData GetTextFaceA
    GetTextMetricsW IntersectClipRect LineTo MoveToEx PolyBezierTo RestoreDC SaveDC SelectClipPath SelectObject
    SetDIBitsToDevice SetMiterLimit SetPolyFillMode SetStretchBltMode StretchDIBits StrokeAndFillPath StrokePath
    WidenPath
}

// From user32.
fail! {
    FillRect GetDC ReleaseDC
}

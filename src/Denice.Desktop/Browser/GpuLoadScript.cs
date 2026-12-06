// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>
/// The page work that keeps the browser's last frame on the GPU through CEF's shutdown, for the crash at quit
/// (<see cref="Denice.Abstractions.Contracts.GraphicsCrashMoment.AtQuit"/>). A WebGL 2 canvas over the whole page is drawn
/// with a fragment shader that loops <see cref="Iterations"/> times a pixel, pass after pass, each pass flushed on its own,
/// until about <see cref="TargetMilliseconds"/> of GPU work is queued: the shader is first compiled and run on one pixel,
/// then one whole pass is timed (drawn, then <c>gl.finish</c>), and the rest are sized from it, at most
/// <see cref="MostPasses"/>. The warm-up keeps the shader's compile out of the timed pass: timed with it, the pass looked
/// slow, too few passes were queued, and 3 of 10 runs did not break (run 47706205472). The page's next frame shows the
/// canvas, so the display's draw and Chromium's copy of that frame back from the GPU wait behind all of it. The copy is
/// still running when CEF tears its GPU thread down, and its cleanup then reaches the GPU scheduler CEF has already freed
/// (#189). The page logs how long the timed pass took and how many passes it queued, as a warning, so Chromium's log
/// keeps it.
/// </summary>
internal static class GpuLoadScript
{
    /// <summary>The GPU work queued in all, in milliseconds: longer than the close, the recording's finish and CEF's shutdown together.</summary>
    internal const int TargetMilliseconds = 6000;

    /// <summary>The most passes queued, whatever the timed pass took.</summary>
    internal const int MostPasses = 600;

    /// <summary>The shader's loop count a pixel, in each pass.</summary>
    internal const int Iterations = 4000;

    /// <summary>Gets the script.</summary>
    internal static string Code { get; } = """
        (() => {
          const target = __TARGET__, most = __MOST__, iterations = __ITERATIONS__;
          const canvas = document.createElement('canvas');
          canvas.width = Math.max(1, Math.round(innerWidth * devicePixelRatio));
          canvas.height = Math.max(1, Math.round(innerHeight * devicePixelRatio));
          canvas.style.cssText = 'position:fixed;left:0;top:0;width:100vw;height:100vh;z-index:2147483647;pointer-events:none';
          document.documentElement.appendChild(canvas);
          const gl = canvas.getContext('webgl2', { antialias: false, preserveDrawingBuffer: true });
          if (!gl) { console.error('DENICE graphics load: no WebGL 2 context'); return; }
          const shader = (type, source) => { const s = gl.createShader(type); gl.shaderSource(s, source); gl.compileShader(s); return s; };
          const program = gl.createProgram();
          gl.attachShader(program, shader(gl.VERTEX_SHADER, `#version 300 es
            void main() { vec2 p = vec2(float((gl_VertexID << 1) & 2), float(gl_VertexID & 2)); gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0); }`));
          gl.attachShader(program, shader(gl.FRAGMENT_SHADER, `#version 300 es
            precision highp float; uniform int n; uniform float seed; out vec4 color;
            void main() {
              float a = seed;
              for (int i = 0; i < n; i++) { a = fract(sin(a * 12.9898 + gl_FragCoord.x * 78.233 + gl_FragCoord.y + float(i)) * 43758.5453); }
              color = vec4(a, a, a, 1.0);
            }`));
          gl.linkProgram(program);
          if (!gl.getProgramParameter(program, gl.LINK_STATUS)) { console.error('DENICE graphics load: ' + gl.getProgramInfoLog(program)); return; }
          gl.useProgram(program);
          gl.uniform1i(gl.getUniformLocation(program, 'n'), iterations);
          const seed = gl.getUniformLocation(program, 'seed');
          const pass = (i) => { gl.uniform1f(seed, i * 0.001); gl.drawArrays(gl.TRIANGLES, 0, 3); gl.flush(); };
          gl.enable(gl.SCISSOR_TEST);
          gl.scissor(0, 0, 1, 1);
          pass(0);
          gl.finish();
          gl.disable(gl.SCISSOR_TEST);
          const start = performance.now();
          pass(0);
          gl.finish();
          const timed = performance.now() - start;
          const passes = Math.min(most, Math.max(1, Math.ceil(target / Math.max(timed, 0.001))));
          for (let i = 1; i <= passes; i++) pass(i);
          console.warn('DENICE graphics load: one pass took ' + timed.toFixed(1) + ' ms; queued ' + passes + ' passes');
        })();
        """.Replace("__TARGET__", TargetMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("__MOST__", MostPasses.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("__ITERATIONS__", Iterations.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
}

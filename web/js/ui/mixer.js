// 兩段之間怎麼接。畫面都不衝不甩，只有交接的地方變柔，才不會看了頭暈。
// 匯出用的是同一套算法（app/Frostline.Clips/Cuts.cl），改一邊要一起改另一邊，成品才會和這裡看到的一樣。
export const CUTS = [
  { id: 'melt', name: '淡化', long: .7 },
  { id: 'focus', name: '柔焦', long: .8 },
  { id: 'light', name: '柔光', long: .9 },
  { id: 'dark', name: '暗場', long: .7 },
  { id: 'open', name: '化開', long: .9 },
  { id: 'none', name: '直接切', long: 0 },
]
export const cutOf = id => CUTS.find(c => c.id === id) ?? CUTS[0]

const VERTEX = `#version 300 es
out vec2 at;
void main() { at = vec2(gl_VertexID & 1, gl_VertexID >> 1); gl_Position = vec4(at.x * 2. - 1., 1. - at.y * 2., 0., 1.); }`

const FRAGMENT = `#version 300 es
precision highp float;
uniform sampler2D a, b;
uniform float k, shape;     // 換到哪裡了（0～1）、寬是高的幾倍
uniform int kind;
in vec2 at;
out vec4 color;

vec3 light(vec4 c) { return c.rgb * c.rgb; }                 // 用光的強度來混，亮的地方才會自然地暈開，不會灰灰的
float ease(float x) { x = clamp(x, 0., 1.); return x * x * (3. - 2. * x); }
float ramp(float wide, float x) { return ease((x + wide) / (2. * wide)); }

// 鏡頭失焦：一個圓裡面的平均
vec3 blur(sampler2D film, float r) {
  if (r < .0008) return light(texture(film, at));
  float level = log2(max(1., r * float(textureSize(film, 0).y) * .25));
  vec3 sum = vec3(0.);
  for (int i = 0; i < 64; i++) {
    float turn = float(i) * 2.399963;
    sum += light(textureLod(film, at + sqrt((float(i) + .5) / 64.) * r * vec2(cos(turn) / shape, sin(turn)), level));
  }
  return sum / 64.;
}
// 從中間往外化開的順序，邊緣帶一點不規則。中間接近 1，四個角接近 0
float field(vec2 q) {
  q -= .5;
  float away = min(length(q * vec2(1.25, .9)) / .77, 1.1) / 1.1;
  float wave = sin(q.x * 7.1 + 1.9 * sin(q.y * 4.3 + .6) + .8) + sin(q.y * 6.3 + 1.6 * sin(q.x * 5.2 + 2.1) + 2.4) + .6 * sin(q.x * 11.7 - q.y * 9.1 + 1.2);
  return .7 * (1. - away) + .3 * (wave / 5.2 + .5);
}
void main() {
  if (kind == 0) { color = vec4(texture(a, at).rgb, 1.); return; }
  float hump = sin(3.14159265 * k), glow = 0., part = ease(k);
  vec3 x;
  if (kind == 2) {
    float r = .0208 * min(1., shape) * pow(hump, 1.15);
    x = mix(blur(a, r), blur(b, r), ease((k - .24) / .52));
  } else if (kind == 4) {
    x = light(k < .5 ? texture(a, at) : texture(b, at)) * pow(abs(cos(3.14159265 * k)), 1.8);
  } else {
    if (kind == 3) {
      float line = at.x + .16 * (at.y - .5), edge = -.48 + 1.96 * ease(k);
      part = ramp(.4, edge - line);
      glow = exp(-pow((line - edge) / .22, 2.)) * pow(hump, .7);
    } else if (kind == 5) {
      float edge = 1.38 - 1.76 * ease(k), here = field(at);
      part = ramp(.38, here - edge);
      glow = .6 * exp(-pow((here - edge) / .19, 2.)) * pow(hump, .7);
    }
    x = mix(light(texture(a, at)), light(texture(b, at)), part);
  }
  color = vec4(sqrt(x * (1. + 1.15 * glow) + vec3(.0495, .0531, .055) * glow), 1.);
}`

/** 把一支或兩支影片畫到畫布上。put 放第幾張；draw 照哪一種轉場畫到哪裡（不給就只畫第一張），swap 是兩張對調；end 是不用了，把顯示卡還回去 */
export function mixer(canvas = document.createElement('canvas')) {
  const gl = canvas.getContext('webgl2', { alpha: false, antialias: false, preserveDrawingBuffer: true })
  if (!gl) return plain(canvas)
  let spots, slots
  function begin() {
    const program = gl.createProgram()
    for (const [type, code] of [[gl.VERTEX_SHADER, VERTEX], [gl.FRAGMENT_SHADER, FRAGMENT]]) {
      const part = gl.createShader(type)
      gl.shaderSource(part, code); gl.compileShader(part); gl.attachShader(program, part)
    }
    gl.linkProgram(program)
    if (!gl.getProgramParameter(program, gl.LINK_STATUS) && !gl.isContextLost()) throw new Error(gl.getProgramInfoLog(program))
    gl.useProgram(program)
    gl.bindVertexArray(gl.createVertexArray())
    spots = Object.fromEntries(['a', 'b', 'k', 'shape', 'kind'].map(n => [n, gl.getUniformLocation(program, n)]))
    slots = ['a', 'b'].map((name, i) => {
      const texture = gl.createTexture()
      gl.activeTexture(gl.TEXTURE0 + i); gl.bindTexture(gl.TEXTURE_2D, texture)
      for (const side of [gl.TEXTURE_WRAP_S, gl.TEXTURE_WRAP_T]) gl.texParameteri(gl.TEXTURE_2D, side, gl.CLAMP_TO_EDGE)
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR)
      gl.uniform1i(spots[name], i)
      return texture
    })
  }
  begin()
  canvas.addEventListener('webglcontextlost', e => e.preventDefault())
  canvas.addEventListener('webglcontextrestored', begin)   // 顯示卡重設過（例如更新驅動程式）
  return {
    canvas,
    size(w, h) { if (canvas.width !== w || canvas.height !== h) Object.assign(canvas, { width: w, height: h }) },
    put(i, source) {
      gl.activeTexture(gl.TEXTURE0 + i); gl.bindTexture(gl.TEXTURE_2D, slots[i])
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, source)
      gl.generateMipmap(gl.TEXTURE_2D)
    },
    draw(cut = null, k = 0, swap = false) {
      gl.viewport(0, 0, canvas.width, canvas.height)
      gl.uniform1i(spots.a, swap ? 1 : 0); gl.uniform1i(spots.b, swap ? 0 : 1)
      gl.uniform1f(spots.shape, canvas.width / canvas.height); gl.uniform1f(spots.k, k)
      gl.uniform1i(spots.kind, cut === 'none' ? 0 : CUTS.findIndex(c => c.id === cut) + 1)
      gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4)
    },
    end() { gl.getExtension('WEBGL_lose_context')?.loseContext() },
  }
}
// 顯示卡不能用的時候：都用最簡單的淡過去代替
function plain(canvas) {
  const pen = canvas.getContext('2d'), kept = []
  const lay = (i, alpha) => { pen.globalAlpha = alpha; pen.drawImage(kept[i], 0, 0, canvas.width, canvas.height) }
  return {
    canvas,
    size(w, h) { if (canvas.width !== w || canvas.height !== h) Object.assign(canvas, { width: w, height: h }) },
    put(i, source) { kept[i] = source },
    draw(cut = null, k = 0, swap = false) { lay(swap ? 1 : 0, 1); if (cut && cut !== 'none') lay(swap ? 0 : 1, k * k * (3 - 2 * k)) },
    end() {},
  }
}

// 兩段之間怎麼接，由 ffmpeg 的 xfade_opencl 在顯示卡上算。
// 和預覽用的 web/js/ui/mixer.js 是同一套算法，改一邊要一起改另一邊，成品才會和預覽一樣。
// ffmpeg 給的 left 是從 1 走到 0；k 反過來，從 0 走到 1。
const sampler_t film = CLK_NORMALIZED_COORDS_FALSE | CLK_ADDRESS_CLAMP_TO_EDGE | CLK_FILTER_LINEAR;

// 用光的強度來混，亮的地方才會自然地暈開，不會灰灰的
float3 lit(read_only image2d_t from, float2 at) { float3 c = read_imagef(from, film, at).xyz; return c * c; }
float ease(float x) { x = clamp(x, 0.f, 1.f); return x * x * (3.f - 2.f * x); }
float ramp(float wide, float x) { return ease((x + wide) / (2.f * wide)); }

// 鏡頭失焦：一個圓裡面的平均
float3 blur(read_only image2d_t from, float2 at, float r) {
  if (r < .5f) return lit(from, at);
  float3 sum = 0.f;
  for (int i = 0; i < 400; i++) {
    float turn = i * 2.399963f;
    sum += lit(from, at + sqrt((i + .5f) / 400.f) * r * (float2)(cos(turn), sin(turn)));
  }
  return sum / 400.f;
}

// 從中間往外化開的順序，邊緣帶一點不規則。中間接近 1，四個角接近 0
float field(float2 q) {
  q -= .5f;
  float away = min(length(q * (float2)(1.25f, .9f)) / .77f, 1.1f) / 1.1f;
  float wave = sin(q.x * 7.1f + 1.9f * sin(q.y * 4.3f + .6f) + .8f) + sin(q.y * 6.3f + 1.6f * sin(q.x * 5.2f + 2.1f) + 2.4f) + .6f * sin(q.x * 11.7f - q.y * 9.1f + 1.2f);
  return .7f * (1.f - away) + .3f * (wave / 5.2f + .5f);
}

void put(write_only image2d_t to, float3 x, float glow) {
  x = x * (1.f + 1.15f * glow) + (float3)(.0495f, .0531f, .055f) * glow;
  write_imagef(to, (int2)(get_global_id(0), get_global_id(1)), (float4)(sqrt(x), 1.f));
}

// at：第幾個像素；q：在整張裡的位置（0～1）
#define CUT(name) kernel void name(write_only image2d_t to, read_only image2d_t a, read_only image2d_t b, float left) { \
  float k = 1.f - left, hump = sin(M_PI_F * k); float2 size = convert_float2(get_image_dim(to)), at = (float2)(get_global_id(0), get_global_id(1)) + .5f, q = at / size;

CUT(melt)
  put(to, mix(lit(a, at), lit(b, at), ease(k)), 0.f);
}
CUT(focus)
  float r = .0208f * min(size.x, size.y) * pow(hump, 1.15f);
  put(to, mix(blur(a, at, r), blur(b, at, r), ease((k - .24f) / .52f)), 0.f);
}
CUT(light)
  float line = q.x + .16f * (q.y - .5f), edge = -.48f + 1.96f * ease(k), far = (line - edge) / .22f;
  put(to, mix(lit(a, at), lit(b, at), ramp(.4f, edge - line)), exp(-far * far) * pow(hump, .7f));
}
CUT(dark)
  put(to, (k < .5f ? lit(a, at) : lit(b, at)) * pow(fabs(cos(M_PI_F * k)), 1.8f), 0.f);
}
CUT(open)
  float edge = 1.38f - 1.76f * ease(k), here = field(q), far = (here - edge) / .19f;
  put(to, mix(lit(a, at), lit(b, at), ramp(.38f, here - edge)), .6f * exp(-far * far) * pow(hump, .7f));
}

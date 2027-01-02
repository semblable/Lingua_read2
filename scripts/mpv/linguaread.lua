-- LinguaRead native integration for mpv and mpv.net (European languages v1)
--
-- Deliberate import contract:
--   Opening files, switching subtitle tracks (sid / secondary-sid / track-list),
--   or changing display settings never auto-imports anything. Only explicitly
--   confirming [Start & Sync Episode to Library] (or [Re-Sync Study Track to Library])
--   inside the Ctrl+l menu posts to POST /api/mpv/session.

local mp = require("mp")
local msg = require("mp.msg")
local utils = require("mp.utils")
local options = require("mp.options")
local input_ok, input = pcall(require, "mp.input")
if not input_ok then input = nil end

local unpack_fn = table.unpack or unpack
local is_windows = package.config:sub(1, 1) == "\\"

math.randomseed(os.time())

local opts = {
  api_url = "http://localhost:5000",
  api_token = "",
  allow_insecure_tls = false,
  curl_path = "",
  ffmpeg_path = "",
  font_name = "Segoe UI",
  font_size = 44,
  ref_font_size = 32,
  margin_bottom = 34,
  subtitle_box = "none",
  hide_osc_during_session = true,
  hover_tooltip = true,
  default_ref_mode = "peek",
  pause_on_hover = false,
  pause_on_click = "auto",
  sync_interval_seconds = 60,
  listening_credit_multiplier = 1.0,
  max_line_width_ratio = 0.84,
  cue_seek_mode = "both",
  cue_seek_max_gap_seconds = 20,
  sub_cache_days = 90,
  sub_delay_step = 0.1,
}
options.read_options(opts, "linguaread")

local function trim(s)
  if type(s) ~= "string" then return "" end
  return (s:gsub("^%s+", ""):gsub("%s+$", ""))
end

local function normalize_base_url(url)
  local cleaned = trim(url):gsub("/+$", ""):gsub("/api$", "")
  if cleaned == "" then return "http://localhost:5000" end
  return cleaned
end

local function resolve_curl_path()
  local custom = trim(opts.curl_path)
  if custom ~= "" then return custom end
  return is_windows and "curl.exe" or "curl"
end

local function resolve_ffmpeg_path()
  local custom = trim(opts.ffmpeg_path)
  if custom ~= "" then return custom end
  return is_windows and "ffmpeg.exe" or "ffmpeg"
end

local BITMAP_SUB_CODECS = {
  hdmv_pgs_subtitle = true,
  dvd_subtitle = true,
  dvb_subtitle = true,
  xsub = true,
  pgs = true,
  vobsub = true,
}

-- ISO 639-2/3 -> LinguaRead 2-letter language codes for visual menu default pre-selection.
local ISO3_TO_ISO2 = {
  fre = "fr", fra = "fr",
  ger = "de", deu = "de",
  spa = "es",
  dut = "nl", nld = "nl",
  pol = "pl",
  cze = "cs", ces = "cs",
  gre = "el", ell = "el",
  rum = "ro", ron = "ro",
  slo = "sk", slk = "sk",
  rus = "ru",
  ukr = "uk",
  ita = "it",
  por = "pt",
  swe = "sv",
  nor = "no", nob = "nb", nno = "nn",
  dan = "da",
  fin = "fi",
  hun = "hu",
  bul = "bg",
  hrv = "hr",
  srp = "sr",
  cat = "ca",
  tur = "tr",
  slv = "sl",
  lit = "lt",
  lav = "lv",
  est = "et",
  isl = "is", ice = "is",
  sqi = "sq", alb = "sq",
  gle = "ga",
  eus = "eu", baq = "eu",
  glg = "gl",
  mlt = "mt",
  cym = "cy", wel = "cy",
  afr = "af",
  bos = "bs",
  mkd = "mk", mac = "mk",
  bel = "be",
  eng = "en",
}

local STATUS_COLORS_BGR = {
  [0] = "FFE099", -- unknown: bright sky blue
  [1] = "7788FF", -- level 1: coral red
  [2] = "55B8FF", -- level 2: amber orange
  [3] = "66EEFF", -- level 3: soft yellow
  [4] = "99EE99", -- level 4: light mint green
  [5] = "FFFFFF", -- known: crisp white
  [6] = "B4B4BE", -- ignored: muted gray
}

local state = {
  active = false,
  live_fallback = false,
  session_gen = 0,
  sync_seq = 0,
  text_id = nil,
  title = "",
  language_id = nil,
  language_code = "",
  study_revision = "",
  study_track_id = nil,
  ref_track_id = nil,
  ref_mode = (opts.default_ref_mode == "always" or opts.default_ref_mode == "hidden") and opts.default_ref_mode or "peek",
  sub_delay = 0,
  ref_sub_delay = 0,
  secondary_sub_delay_supported = false,
  auto_translate_override = "auto", -- "auto" | "on" | "off"

  cues = {},
  ref_cues = {},
  word_cache = {},           -- key -> { wordId, status, translation }
  manually_graded = {},      -- key -> true (protects against background auto-translate overwrite)
  term_save_seq = {},        -- key -> monotonic save sequence
  term_status_seq = {},      -- key -> monotonic explicit grade sequence
  next_save_seq = 0,
  appending_terms = {},      -- key -> true while + AI request is in flight

  languages = {},
  languages_loaded = false,
  languages_loading = false,
  server_prefs = {
    translationTargetLanguageCode = "EN",
    pauseOnWordClick = false,
    autoTranslateWords = true,
    autoTranslateOnOpen = false,
    autoTranslateWordStatus = 5,
    wordTranslationProvider = "deepl",
    defaultLanguageId = 0,
  },

  osd_w = 1280,
  osd_h = 720,
  res_x = 1920,
  res_y = 1080,

  mouse_vx = -1,
  mouse_vy = -1,
  mouse_in_window = false,
  hover_cue_idx = nil,
  hover_tok_idx = nil,
  hover_in_sub_zone = false,
  hover_button_idx = nil,

  current_cue_idx = nil,
  current_ref_key = "",
  live_sub_text = "",
  pause_at_cue_end = false,
  cue_end_paused_idx = nil,
  paused_by_script = false,
  paused_by_hover = false,
  paused_by_menu = false,

  popup = nil, -- { cue_idx, anchor_idx, start_idx, end_idx, term, status, translation, provider, sentence_translation, loading, loading_sentence, appending, lookup_seq, sent_seq, error, buttons = {} }
  popup_rect = nil,
  text_input_active = false,
  text_input_timer = nil,
  text_input_seq = 0,
  drag = nil, -- { cue_idx, anchor_idx, current_idx, start_vx, start_vy, moved }
  token_rects = {},
  sub_zone_rect = nil,

  menu_open = false,
  menu_loading = false,
  menu_busy = false,
  menu_error = nil,
  menu_status = nil,
  menu_confirm_resync = false,
  menu_cursor = 1,
  menu_rows = {},
  menu_draft = nil,
  menu_rect = nil,
  menu_hover_row = nil,
  menu_hover_part = nil, -- "prev" | "next" | nil

  saved_sub_vis = nil,
  saved_sec_sub_vis = nil,
  osc_suppressed = false,
  saved_window_dragging = nil,
  window_dragging_suppressed = false,

  toast_text = nil,
  toast_timer = nil,

  -- Listening / progress accounting
  is_playing = false,
  play_wall_start = nil,
  accumulated_seconds = 0,
  credit_accumulated_seconds = 0,
  last_progress_pos = nil,
  last_known_pos = nil,
  last_cue_seek_idx = nil,
  last_cue_seek_wall = 0,
  last_cue_seek_target = nil,
  last_cue_seek_origin = nil,
  sync_timer = nil,
  event_seq = 0,

  modal_keys_bound = false,
  session_keys_bound = false,
  cue_seek_keys_bound = false,
  cue_seek_bound_mode = nil,
  word_hover_keys_bound = false,
  popup_keys_bound = false,
  drag_keys_bound = false,
  mouse_select_keys_bound = false,
}

local overlay_main = mp.create_osd_overlay("ass-events")
local overlay_popup = mp.create_osd_overlay("ass-events")
local overlay_menu = mp.create_osd_overlay("ass-events")

-- Forward declarations for mutual calls
local render_all
local update_keybindings
local close_popup
local recompute_hover_from_mouse
local sync_cues_for_pos
local point_in_rect

---------------------------------------------------------------------------
-- Pure-Lua JSON encoder (handles nil-omission, UTF-8 pass-through, arrays)
---------------------------------------------------------------------------
local json = {}

local function json_escape_str(s)
  local out = s:gsub('[\\"%c]', function(c)
    if c == '"' then return '\\"'
    elseif c == '\\' then return '\\\\'
    elseif c == '\b' then return '\\b'
    elseif c == '\f' then return '\\f'
    elseif c == '\n' then return '\\n'
    elseif c == '\r' then return '\\r'
    elseif c == '\t' then return '\\t'
    else return string.format('\\u%04x', string.byte(c))
    end
  end)
  return '"' .. out .. '"'
end

local function is_array_table(t)
  if t.__is_array then return true end
  local max_idx = 0
  local count = 0
  for k, _ in pairs(t) do
    if type(k) == "number" and k >= 1 and math.floor(k) == k then
      if k > max_idx then max_idx = k end
      count = count + 1
    else
      return false
    end
  end
  return count > 0 and max_idx == count
end

function json.encode(val)
  local tv = type(val)
  if val == nil then
    return "null"
  elseif tv == "boolean" then
    return val and "true" or "false"
  elseif tv == "number" then
    if val ~= val or val == math.huge or val == -math.huge then
      return "0"
    end
    if math.floor(val) == val and math.abs(val) < 1e14 then
      return string.format("%.0f", val)
    end
    return string.format("%.6f", val):gsub("0+$", ""):gsub("%.$", "")
  elseif tv == "string" then
    return json_escape_str(val)
  elseif tv == "table" then
    if is_array_table(val) then
      local parts = {}
      for i = 1, #val do
        parts[i] = json.encode(val[i])
      end
      return "[" .. table.concat(parts, ",") .. "]"
    else
      local parts = {}
      for k, v in pairs(val) do
        if k ~= "__is_array" and v ~= nil then
          parts[#parts + 1] = json_escape_str(tostring(k)) .. ":" .. json.encode(v)
        end
      end
      return "{" .. table.concat(parts, ",") .. "}"
    end
  end
  return "null"
end

function json.empty_array()
  return { __is_array = true }
end

---------------------------------------------------------------------------
-- Pure-Lua UTF-8 & European proportional width measurement
---------------------------------------------------------------------------
local utf8x = {}

function utf8x.codepoints(s)
  local cps = {}
  if type(s) ~= "string" or s == "" then return cps end
  local i = 1
  local n = #s
  while i <= n do
    local b1 = string.byte(s, i)
    if b1 < 0x80 then
      cps[#cps + 1] = b1
      i = i + 1
    elseif b1 >= 0xC2 and b1 <= 0xDF and i + 1 <= n then
      local b2 = string.byte(s, i + 1)
      if b2 >= 0x80 and b2 <= 0xBF then
        cps[#cps + 1] = (b1 - 0xC0) * 64 + (b2 - 0x80)
        i = i + 2
      else
        cps[#cps + 1] = 0xFFFD
        i = i + 1
      end
    elseif b1 >= 0xE0 and b1 <= 0xEF and i + 2 <= n then
      local b2 = string.byte(s, i + 1)
      local b3 = string.byte(s, i + 2)
      if b2 >= 0x80 and b2 <= 0xBF and b3 >= 0x80 and b3 <= 0xBF then
        cps[#cps + 1] = (b1 - 0xE0) * 4096 + (b2 - 0x80) * 64 + (b3 - 0x80)
        i = i + 3
      else
        cps[#cps + 1] = 0xFFFD
        i = i + 1
      end
    elseif b1 >= 0xF0 and b1 <= 0xF4 and i + 3 <= n then
      local b2 = string.byte(s, i + 1)
      local b3 = string.byte(s, i + 2)
      local b4 = string.byte(s, i + 3)
      if b2 >= 0x80 and b2 <= 0xBF and b3 >= 0x80 and b3 <= 0xBF and b4 >= 0x80 and b4 <= 0xBF then
        cps[#cps + 1] = (b1 - 0xF0) * 262144 + (b2 - 0x80) * 4096 + (b3 - 0x80) * 64 + (b4 - 0x80)
        i = i + 4
      else
        cps[#cps + 1] = 0xFFFD
        i = i + 1
      end
    else
      cps[#cps + 1] = 0xFFFD
      i = i + 1
    end
  end
  return cps
end

function utf8x.encode_cp(cp)
  if type(cp) ~= "number" then return "" end
  cp = math.floor(cp)
  if cp < 0 or cp > 0x10FFFF or (cp >= 0xD800 and cp <= 0xDFFF) then
    return "\239\191\189"
  end
  if cp < 0x80 then
    return string.char(cp)
  elseif cp < 0x800 then
    local b1 = 0xC0 + math.floor(cp / 64)
    local b2 = 0x80 + (cp % 64)
    return string.char(b1, b2)
  elseif cp < 0x10000 then
    local b1 = 0xE0 + math.floor(cp / 4096)
    local b2 = 0x80 + (math.floor(cp / 64) % 64)
    local b3 = 0x80 + (cp % 64)
    return string.char(b1, b2, b3)
  else
    local b1 = 0xF0 + math.floor(cp / 262144)
    local b2 = 0x80 + (math.floor(cp / 4096) % 64)
    local b3 = 0x80 + (math.floor(cp / 64) % 64)
    local b4 = 0x80 + (cp % 64)
    return string.char(b1, b2, b3, b4)
  end
end

function utf8x.lower(s)
  if type(s) ~= "string" or s == "" then return "" end
  local cps = utf8x.codepoints(s)
  local out = {}
  for i = 1, #cps do
    local cp = cps[i]
    if cp >= 0x41 and cp <= 0x5A then
      cp = cp + 32
    elseif (cp >= 0xC0 and cp <= 0xD6) or (cp >= 0xD8 and cp <= 0xDE) then
      cp = cp + 32
    elseif cp >= 0x0100 and cp <= 0x017F then
      if cp == 0x0130 then
        cp = 0x0069
      elseif cp == 0x0178 then
        cp = 0x00FF
      elseif (cp >= 0x0100 and cp <= 0x012E)
          or (cp >= 0x0132 and cp <= 0x0136)
          or (cp >= 0x014A and cp <= 0x0176) then
        if (cp % 2) == 0 then cp = cp + 1 end
      elseif (cp >= 0x0139 and cp <= 0x0147)
          or (cp >= 0x0179 and cp <= 0x017D) then
        if (cp % 2) == 1 then cp = cp + 1 end
      end
    elseif cp == 0x0218 or cp == 0x021A then
      cp = cp + 1
    elseif cp >= 0x0386 and cp <= 0x03AB then
      if (cp >= 0x0391 and cp <= 0x03A1) or (cp >= 0x03A3 and cp <= 0x03AB) then
        cp = cp + 32
      elseif cp == 0x0386 then
        cp = 0x03AC
      elseif cp >= 0x0388 and cp <= 0x038A then
        cp = cp + 37
      elseif cp == 0x038C then
        cp = 0x03CC
      elseif cp >= 0x038E and cp <= 0x038F then
        cp = cp + 63
      end
    elseif cp >= 0x0400 and cp <= 0x042F then
      if cp >= 0x0410 then
        cp = cp + 32
      else
        cp = cp + 80
      end
    elseif cp == 0x0490 then
      cp = 0x0491
    end
    out[i] = utf8x.encode_cp(cp)
  end
  return table.concat(out)
end

local NARROW_CP = {
  [0x69] = true, [0x6C] = true, [0x49] = true, [0x6A] = true, [0x74] = true,
  [0x66] = true, [0x72] = true, [0x21] = true, [0x22] = true, [0x2D] = true,
  [0x7C] = true, [0x2E] = true, [0x2C] = true, [0x3A] = true, [0x3B] = true,
  [0x27] = true, [0x31] = true, [0x60] = true, [0x28] = true, [0x29] = true,
  [0x5B] = true, [0x5D] = true, [0x2F] = true, [0xA1] = true, [0xBF] = true,
  [0xB7] = true, [0x2018] = true, [0x2019] = true, [0x201C] = true, [0x201D] = true,
  [0x03B9] = true, [0x03AF] = true, [0x0399] = true, [0x0456] = true, [0x0406] = true,
}

local WIDE_CP = {
  [0x6D] = true, [0x77] = true, [0x4D] = true, [0x57] = true, [0x40] = true,
  [0x25] = true, [0x2014] = true, [0x2026] = true,
  [0x0416] = true, [0x0428] = true, [0x0429] = true, [0x042E] = true, [0x042B] = true, [0x0424] = true,
  [0x0436] = true, [0x0448] = true, [0x0449] = true, [0x044E] = true, [0x044B] = true, [0x0444] = true,
  [0x03A9] = true, [0x03C9] = true, [0x03CE] = true, [0x038F] = true,
}

local function codepoint_em_width(cp)
  if (cp >= 0x0300 and cp <= 0x036F)
     or (cp >= 0x1AB0 and cp <= 0x1AFF)
     or (cp >= 0x1DC0 and cp <= 0x1DFF)
     or (cp >= 0x20D0 and cp <= 0x20FF)
     or (cp >= 0xFE20 and cp <= 0xFE2F)
     or cp == 0x200B or cp == 0x200C or cp == 0x200D then
    return 0.0
  end
  if cp == 0x20 or cp == 0xA0 then return 0.22 end
  if NARROW_CP[cp] then return 0.23 end
  if WIDE_CP[cp] then return 0.65 end
  if (cp >= 0x41 and cp <= 0x5A)
     or (cp >= 0xC0 and cp <= 0xDE and cp ~= 0xD7)
     or (cp >= 0x0400 and cp <= 0x042F)
     or (cp >= 0x0391 and cp <= 0x03AB) then
    return 0.50
  end
  return 0.40
end

function utf8x.measure_px(s, font_size)
  local cps = utf8x.codepoints(s)
  local em = 0.0
  for i = 1, #cps do
    em = em + codepoint_em_width(cps[i])
  end
  return em * font_size
end

function utf8x.len(s)
  return #utf8x.codepoints(s)
end

function utf8x.truncate(s, max_cps)
  local cps = utf8x.codepoints(s)
  if #cps <= max_cps then return s end
  -- Approximate safe UTF-8 boundary walk
  local count = 0
  local i = 1
  local n = #s
  while i <= n and count < math.max(1, max_cps - 1) do
    local b = string.byte(s, i)
    local step = 1
    if b >= 0xF0 then step = 4
    elseif b >= 0xE0 then step = 3
    elseif b >= 0xC2 then step = 2
    end
    if i + step - 1 > n then break end
    i = i + step
    count = count + 1
  end
  return s:sub(1, i - 1) .. "…"
end

function utf8x.truncate_bytes(s, max_bytes)
  if type(s) ~= "string" or #s <= max_bytes then return s or "" end
  local i = 1
  local last_good = 0
  local n = #s
  while i <= n do
    local b = string.byte(s, i)
    local step = 1
    if b >= 0xF0 then step = 4
    elseif b >= 0xE0 then step = 3
    elseif b >= 0xC2 then step = 2
    end
    if i + step - 1 > max_bytes or i + step - 1 > n then break end
    last_good = i + step - 1
    i = i + step
  end
  return s:sub(1, last_good)
end

local function ass_escape(s)
  if type(s) ~= "string" then return "" end
  return (s:gsub("\r\n", " "):gsub("[\r\n]", " "):gsub("\\", "\\\226\128\139"):gsub("{", "\\{"):gsub("}", "\\}"))
end

---------------------------------------------------------------------------
-- Non-blocking curl HTTP client (--config temp file on Windows, stdin elsewhere)
---------------------------------------------------------------------------
local net = {
  _req_seq = 0,
  _temp_files = {},
}

local function curl_quote(s)
  return '"' .. tostring(s)
    :gsub('\\', '\\\\')
    :gsub('"', '\\"')
    :gsub('\r', '\\r')
    :gsub('\n', '\\n')
    :gsub('\t', '\\t') .. '"'
end

local function write_windows_curl_config(config_text, playback_only)
  net._req_seq = net._req_seq + 1
  local filename = string.format("linguaread-curl-%d-%d-%d.cfg", os.time(), net._req_seq, math.random(100000, 999999))

  local candidates = {}
  local env_temp = trim(os.getenv("TEMP") or "")
  if env_temp ~= "" then candidates[#candidates + 1] = env_temp end
  local env_tmp = trim(os.getenv("TMP") or "")
  if env_tmp ~= "" and env_tmp ~= env_temp then candidates[#candidates + 1] = env_tmp end
  local mpv_dir = trim(mp.command_native({"expand-path", "~~/"}) or "")
  if mpv_dir ~= "" then candidates[#candidates + 1] = mpv_dir end
  local sys_root = trim(os.getenv("SystemRoot") or "")
  if sys_root ~= "" then
    candidates[#candidates + 1] = utils.join_path(sys_root, "Temp")
  end

  for i = 1, #candidates do
    local path = utils.join_path(candidates[i], filename)
    local f = io.open(path, "wb")
    if f then
      local ok_write = f:write(config_text)
      local ok_close = f:close()
      if ok_write and ok_close ~= false then
        net._temp_files[path] = { playback_only = (playback_only == true) }
        return path, nil
      end
      os.remove(path)
    end
  end

  return nil, "Failed to write temporary curl config file."
end

function net.cleanup_temp_files()
  local remaining = {}
  for path, meta in pairs(net._temp_files) do
    if type(meta) ~= "table" or meta.playback_only then
      os.remove(path)
    else
      remaining[path] = meta
    end
  end
  net._temp_files = remaining
end

function net.request(method, path, body_tbl, options_arg, callback)
  local req_opts = options_arg or {}
  local base = normalize_base_url(opts.api_url)
  local url = base .. path
  local timeout = req_opts.timeout or 30
  local playback_only = true
  if req_opts.playback_only ~= nil then
    playback_only = req_opts.playback_only
  end

  local cfg = {
    "silent",
    "show-error",
    "compressed",
    "connect-timeout = 10",
    "max-time = " .. tostring(timeout),
    "request = " .. method,
    "url = " .. curl_quote(url),
    'header = "X-Requested-With: XMLHttpRequest"',
    'header = "Content-Type: application/json; charset=utf-8"',
    'header = "Accept: application/json"',
  }

  local token = trim(opts.api_token)
  if token ~= "" then
    cfg[#cfg + 1] = "header = " .. curl_quote("Authorization: Bearer " .. token)
  end

  if opts.allow_insecure_tls then
    cfg[#cfg + 1] = "insecure"
  end

  if body_tbl ~= nil then
    local payload = type(body_tbl) == "string" and body_tbl or json.encode(body_tbl)
    cfg[#cfg + 1] = "data-raw = " .. curl_quote(payload)
  end

  cfg[#cfg + 1] = 'write-out = "\\n__LR_HTTP_STATUS__:%{http_code}"'

  local config_text = table.concat(cfg, "\n") .. "\n"
  local temp_path = nil
  local cmd
  if is_windows then
    local write_err
    temp_path, write_err = write_windows_curl_config(config_text, playback_only)
    if not temp_path then
      if callback then callback(false, nil, 0, write_err) end
      return
    end
    cmd = {
      name = "subprocess",
      args = { resolve_curl_path(), "--config", temp_path },
      capture_stdout = true,
      capture_stderr = true,
      playback_only = playback_only,
    }
  else
    -- mpv's Win32 subprocess ignores stdin_data, so stdin piping is only used on POSIX.
    cmd = {
      name = "subprocess",
      args = { resolve_curl_path(), "--config", "-" },
      stdin_data = config_text,
      capture_stdout = true,
      capture_stderr = true,
      playback_only = playback_only,
    }
  end

  local function handle_result(success, result, error_str)
    if temp_path then
      os.remove(temp_path)
      net._temp_files[temp_path] = nil
    end
    if not callback then return end
    if not success or not result then
      callback(false, nil, 0, error_str or "Failed to launch curl")
      return
    end

    local stdout = result.stdout or ""
    local stderr = trim(result.stderr or "")
    local body_part, code_str = stdout:match("^(.-)\r?\n?__LR_HTTP_STATUS__:(%d+)%s*$")
    local http_status = tonumber(code_str) or 0

    if result.status ~= 0 and http_status == 0 then
      local err_msg = stderr ~= "" and stderr or ("curl exited with status " .. tostring(result.status))
      if result.status == 60 and not opts.allow_insecure_tls then
        err_msg = "SSL certificate verification failed (curl 60). Set allow_insecure_tls=yes in linguaread.conf only if using a self-signed dev/staging cert."
      end
      callback(false, nil, 0, err_msg)
      return
    end

    local raw_body = trim(body_part or "")
    local parsed = nil
    if raw_body ~= "" then
      parsed = utils.parse_json(raw_body)
    end

    if http_status >= 200 and http_status < 300 then
      callback(true, parsed, http_status, nil)
      return
    end

    local err_msg = "HTTP " .. tostring(http_status)
    if type(parsed) == "table" and type(parsed.message) == "string" and parsed.message ~= "" then
      err_msg = parsed.message
    elseif type(parsed) == "table" and type(parsed.title) == "string" and parsed.title ~= "" then
      err_msg = parsed.title
    elseif raw_body ~= "" then
      err_msg = raw_body
    elseif stderr ~= "" then
      err_msg = stderr
    end

    if http_status == 401 then
      err_msg = "Unauthorized (401). Check api_token in linguaread.conf."
    elseif http_status == 403 and err_msg == "HTTP 403" then
      err_msg = "Forbidden (403). Check LocalMode/X-Requested-With or token scope."
    end

    callback(false, parsed, http_status, err_msg)
  end

  if req_opts.sync == true then
    local res, err = mp.command_native(cmd)
    handle_result(res ~= nil, res, err)
  else
    mp.command_native_async(cmd, handle_result)
  end
end

---------------------------------------------------------------------------
-- Subtitle extraction (Windows Unicode safe) & SRT / VTT / ASS sanitization
---------------------------------------------------------------------------
local sub = {}

local HTML_ENTITIES = {
  amp = "&",
  lt = "<",
  gt = ">",
  quot = '"',
  apos = "'",
  nbsp = " ",
  ["#39"] = "'",
  ["#x27"] = "'",
  ["#34"] = '"',
}

local function decode_entities(s)
  s = s:gsub("&([%w#]+);", function(ent)
    local lower = ent:lower()
    if HTML_ENTITIES[lower] then return HTML_ENTITIES[lower] end
    local dec = lower:match("^#(%d+)$")
    if dec then
      local n = tonumber(dec)
      if n == 38 then return "&"
      elseif n == 60 then return "<"
      elseif n == 62 then return ">"
      elseif n == 34 then return '"'
      elseif n == 39 then return "'"
      elseif n == 160 then return " "
      end
    end
    return "&" .. ent .. ";"
  end)
  return s
end

local function sanitize_dialogue_text(raw, is_ass)
  if type(raw) ~= "string" then return "" end
  local s = raw
  if is_ass then
    if s:find("\\p[1-9]") then
      return ""
    end
    s = s:gsub("{[^}]*}", "")
    s = s:gsub("\\h", " ")
    s = s:gsub("\\N", "\n"):gsub("\\n", "\n")
  else
    s = s:gsub("{[^}]*}", "")
    -- Remove VTT timestamp tags <00:00:00.000> and HTML tags <i>, <font ...>, etc.
    s = s:gsub("<[^>]+>", "")
  end
  s = decode_entities(s)
  s = s:gsub("\r\n", "\n"):gsub("\r", "\n")
  -- Clean whitespace per line while preserving deliberate line breaks
  local lines = {}
  for line in (s .. "\n"):gmatch("([^\n]*)\n") do
    local cleaned = trim(line:gsub("[ \t]+", " "))
    if cleaned ~= "" then
      lines[#lines + 1] = cleaned
    end
  end
  return table.concat(lines, "\n")
end

local function parse_ass_time(ts)
  local h, m, s, cs = trim(ts):match("^(%d+):(%d%d):(%d%d)%.(%d%d)$")
  if not h then
    h, m, s, cs = trim(ts):match("^(%d+):(%d%d):(%d%d),(%d%d)$")
  end
  if not h then return nil end
  return tonumber(h) * 3600 + tonumber(m) * 60 + tonumber(s) + tonumber(cs) / 100
end

local function parse_srt_vtt_time(ts)
  local s = trim(ts)
  local h, m, sec, ms = s:match("^(%d+):(%d%d):(%d%d)[,.](%d%d%d)")
  if h then
    return tonumber(h) * 3600 + tonumber(m) * 60 + tonumber(sec) + tonumber(ms) / 1000
  end
  local m2, sec2, ms2 = s:match("^(%d+):(%d%d)[,.](%d%d%d)")
  if m2 then
    return tonumber(m2) * 60 + tonumber(sec2) + tonumber(ms2) / 1000
  end
  return nil
end

local function is_non_dialogue_ass_style(style_name, effect_name)
  local combined = (" " .. tostring(style_name or "") .. " " .. tostring(effect_name or "") .. " ")
    :lower()
    :gsub("[^%a%d]+", " ")
  local blocked_words = {
    "sign", "signs", "typeset", "typesetting", "title", "titles",
    "logo", "logos", "karaoke", "template", "code", "fx", "op", "ed",
  }
  for i = 1, #blocked_words do
    if combined:find(" " .. blocked_words[i] .. " ", 1, true) then
      return true
    end
  end
  if combined:find(" op%d+ ") or combined:find(" ed%d+ ") then
    return true
  end
  return false
end

local function finalize_cues(raw_cues)
  table.sort(raw_cues, function(a, b)
    if a.startSeconds ~= b.startSeconds then
      return a.startSeconds < b.startSeconds
    end
    if a.endSeconds ~= b.endSeconds then
      return a.endSeconds < b.endSeconds
    end
    return a._order < b._order
  end)

  local out = {}
  for i = 1, #raw_cues do
    local cue = raw_cues[i]
    local prev = out[#out]
    if prev and prev.text == cue.text and (cue.startSeconds - prev.endSeconds) < 0.2 then
      if cue.endSeconds > prev.endSeconds then
        prev.endSeconds = cue.endSeconds
      end
    else
      out[#out + 1] = {
        startSeconds = cue.startSeconds,
        endSeconds = cue.endSeconds,
        text = cue.text,
      }
    end
  end
  return out
end

local function split_ass_format(fmt_line)
  local cols = {}
  for part in (fmt_line .. ","):gmatch("([^,]*),") do
    cols[#cols + 1] = trim(part):lower()
  end
  return cols
end

local function split_n_fields(line, num_cols)
  local fields = {}
  local start_pos = 1
  local len = #line
  for i = 1, num_cols - 1 do
    local comma = line:find(",", start_pos, true)
    if not comma then break end
    fields[i] = line:sub(start_pos, comma - 1)
    start_pos = comma + 1
  end
  if #fields == num_cols - 1 and start_pos <= len + 1 then
    fields[num_cols] = line:sub(start_pos)
  end
  return fields
end

function sub.parse_ass(content)
  local cues = {}
  local in_events = false
  local col_map = { start = 2, ["end"] = 3, style = 4, name = 5, effect = 9, text = 10 }
  local num_cols = 10
  local order = 0

  content = content:gsub("^\239\187\191", ""):gsub("\r\n", "\n"):gsub("\r", "\n")
  for line in (content .. "\n"):gmatch("([^\n]*)\n") do
    local section = line:match("^%s*%[([^%]]+)%]%s*$")
    if section then
      in_events = section:lower() == "events"
    elseif in_events then
      local fmt = line:match("^[Ff][Oo][Rr][Mm][Aa][Tt]:%s*(.+)$")
      if fmt then
        local cols = split_ass_format(fmt)
        if #cols >= 2 then
          num_cols = #cols
          col_map = {}
          for idx = 1, #cols do
            col_map[cols[idx]] = idx
          end
        end
      else
        local dial = line:match("^[Dd][Ii][Aa][Ll][Oo][Gg][Uu][Ee]:%s*(.+)$")
        if dial then
          local fields = split_n_fields(dial, num_cols)
          local start_s = parse_ass_time(fields[col_map.start or 2] or "")
          local end_s = parse_ass_time(fields[col_map["end"] or 3] or "")
          local style_val = col_map.style and fields[col_map.style] or ""
          local effect_val = col_map.effect and fields[col_map.effect] or ""
          local raw_text = col_map.text and fields[col_map.text] or ""
          if start_s and end_s and end_s >= start_s and not is_non_dialogue_ass_style(style_val, effect_val) then
            local text = sanitize_dialogue_text(raw_text, true)
            if text ~= "" then
              order = order + 1
              cues[#cues + 1] = {
                startSeconds = start_s,
                endSeconds = end_s,
                text = text,
                _order = order,
              }
            end
          end
        end
      end
    end
  end

  return finalize_cues(cues)
end

function sub.parse_srt_or_vtt(content)
  local cues = {}
  local normalized = content:gsub("^\239\187\191", ""):gsub("\r\n", "\n"):gsub("\r", "\n")
  local lines = {}
  for line in (normalized .. "\n"):gmatch("([^\n]*)\n") do
    lines[#lines + 1] = line
  end

  local order = 0
  local i = 1
  local total = #lines

  -- Skip optional WEBVTT header
  if total >= 1 and lines[1]:match("^WEBVTT") then
    i = 2
  end

  while i <= total do
    local line = lines[i]
    local trimmed_line = trim(line)

    if trimmed_line == "" then
      i = i + 1
    elseif trimmed_line:match("^NOTE%f[%s]") or trimmed_line == "NOTE"
        or trimmed_line:match("^STYLE%f[%s]") or trimmed_line == "STYLE"
        or trimmed_line:match("^REGION%f[%s]") or trimmed_line == "REGION" then
      i = i + 1
      while i <= total and trim(lines[i]) ~= "" do
        i = i + 1
      end
    elseif line:find("-->", 1, true) then
      local left_ts, right_ts = line:match("^(.-)%s*%-%->%s*(.+)$")
      local start_s = left_ts and parse_srt_vtt_time(left_ts)
      local end_s = right_ts and parse_srt_vtt_time(right_ts)
      i = i + 1
      local text_lines = {}
      while i <= total and trim(lines[i]) ~= "" do
        text_lines[#text_lines + 1] = lines[i]
        i = i + 1
      end
      if start_s and end_s and end_s >= start_s then
        local text = sanitize_dialogue_text(table.concat(text_lines, "\n"), false)
        if text ~= "" then
          order = order + 1
          cues[#cues + 1] = {
            startSeconds = start_s,
            endSeconds = end_s,
            text = text,
            _order = order,
          }
        end
      end
    else
      i = i + 1
    end
  end

  return finalize_cues(cues)
end

function sub.parse_auto(content, ext_hint)
  if type(content) ~= "string" or content == "" then return {} end
  local head = content:sub(1, 2048)
  if (ext_hint and (ext_hint == "ass" or ext_hint == "ssa"))
     or head:find("[Events]", 1, true)
     or head:find("Dialogue:", 1, true) then
    return sub.parse_ass(content)
  end
  return sub.parse_srt_or_vtt(content)
end

local function is_utf16_or_binary(data)
  if #data >= 2 then
    local b1, b2 = string.byte(data, 1, 2)
    if (b1 == 0xFF and b2 == 0xFE) or (b1 == 0xFE and b2 == 0xFF) then
      return true
    end
  end
  if data:sub(1, 256):find("\0", 1, true) then
    return true
  end
  return false
end

local function resolve_external_path(ext_path)
  if type(ext_path) ~= "string" or ext_path == "" then return "" end
  if ext_path:match("^https?://")
     or ext_path:match("^[A-Za-z]:[/\\]")
     or ext_path:match("^[/\\][/\\]")
     or ext_path:sub(1, 1) == "/" then
    return ext_path
  end
  local wd = mp.get_property("working-directory") or ""
  if wd ~= "" then
    return utils.join_path(wd, ext_path)
  end
  return ext_path
end

local SUB_CACHE_MAX_FILES = 500
local SUB_CACHE_MAX_BYTES = 16 * 1024 * 1024

local function get_sub_cache_days()
  local d = tonumber(opts.sub_cache_days)
  if d == nil or d ~= d then return 90 end
  if d <= 0 then return 0 end
  return d
end

local function hash_cache_key(s)
  local h1, h2 = 2166136261, 5381
  local m1, m2 = 4294967291, 4294967279
  for i = 1, #s do
    local b = string.byte(s, i)
    h1 = (h1 * 131 + b) % m1
    h2 = (h2 * 65599 + b) % m2
  end
  return string.format("%08x%08x", h1, h2)
end

local function sanitize_cache_key(s)
  return (tostring(s or ""):gsub("[\r\n]+", " "))
end

local function ensure_dir_exists(dir)
  if type(dir) ~= "string" or dir == "" then return false end
  local info = utils.file_info(dir)
  if info then return info.is_dir == true end
  if is_windows then
    if dir:find('[&|^<>%%!"()]', 1) then return false end
    mp.command_native({
      name = "subprocess",
      args = { "cmd.exe", "/d", "/e:on", "/c", "mkdir", dir },
      capture_stdout = true,
      capture_stderr = true,
      playback_only = false,
    })
  else
    mp.command_native({
      name = "subprocess",
      args = { "mkdir", "-p", dir },
      capture_stdout = true,
      capture_stderr = true,
      playback_only = false,
    })
  end
  local after = utils.file_info(dir)
  return after ~= nil and after.is_dir == true
end

local function prune_sub_cache_once(cache_dir, ttl_days)
  if sub._cache_pruned or not cache_dir or ttl_days <= 0 then return end
  sub._cache_pruned = true
  local entries = utils.readdir(cache_dir, "files")
  if type(entries) ~= "table" then return end

  local now = os.time()
  local ttl_sec = ttl_days * 86400
  local kept = {}

  for i = 1, #entries do
    local name = entries[i]
    local full_path = utils.join_path(cache_dir, name)
    if name:match("^sub%-[0-9a-f]+%.ass%.tmp%.%d+%.%d+$") then
      local info = utils.file_info(full_path)
      if not info or not info.mtime or (now - info.mtime) > 3600 then
        os.remove(full_path)
      end
    elseif name:match("^sub%-[0-9a-f]+%.ass$") then
      local info = utils.file_info(full_path)
      if info and info.mtime and (now - info.mtime) > ttl_sec then
        os.remove(full_path)
      else
        kept[#kept + 1] = { path = full_path, mtime = (info and info.mtime) or now }
      end
    end
  end

  if #kept > SUB_CACHE_MAX_FILES then
    table.sort(kept, function(a, b) return a.mtime < b.mtime end)
    for i = 1, (#kept - SUB_CACHE_MAX_FILES) do
      os.remove(kept[i].path)
    end
  end
end

local function resolve_sub_cache_dir(ttl_days)
  if sub._cache_dir then return sub._cache_dir end

  local candidates = {}
  local mpv_dir = trim(mp.command_native({"expand-path", "~~/"}) or "")
  if mpv_dir ~= "" then
    candidates[#candidates + 1] = utils.join_path(mpv_dir, "linguaread-sub-cache")
  end
  if is_windows then
    local local_app = trim(os.getenv("LOCALAPPDATA") or "")
    if local_app ~= "" then
      candidates[#candidates + 1] = utils.join_path(local_app, "linguaread-mpv-cache")
    end
    local env_temp = trim(os.getenv("TEMP") or "")
    if env_temp ~= "" then
      candidates[#candidates + 1] = utils.join_path(env_temp, "linguaread-sub-cache")
    end
    local env_tmp = trim(os.getenv("TMP") or "")
    if env_tmp ~= "" and env_tmp ~= env_temp then
      candidates[#candidates + 1] = utils.join_path(env_tmp, "linguaread-sub-cache")
    end
    local sys_root = trim(os.getenv("SystemRoot") or "")
    if sys_root ~= "" then
      candidates[#candidates + 1] = utils.join_path(utils.join_path(sys_root, "Temp"), "linguaread-sub-cache")
    end
  else
    local xdg = trim(os.getenv("XDG_CACHE_HOME") or "")
    if xdg ~= "" then
      candidates[#candidates + 1] = utils.join_path(xdg, "linguaread-mpv")
    else
      local home = trim(os.getenv("HOME") or "")
      if home ~= "" then
        candidates[#candidates + 1] = utils.join_path(utils.join_path(home, ".cache"), "linguaread-mpv")
      end
    end
    local env_temp = trim(os.getenv("TMPDIR") or "")
    if env_temp == "" then env_temp = "/tmp" end
    candidates[#candidates + 1] = utils.join_path(env_temp, "linguaread-sub-cache")
  end

  for i = 1, #candidates do
    local dir = candidates[i]
    if ensure_dir_exists(dir) then
      local probe = utils.join_path(dir, ".lr-probe-" .. tostring(os.time()))
      local pf = io.open(probe, "wb")
      if pf then
        local ok_w = pf:write("ok")
        local ok_c = pf:close()
        os.remove(probe)
        if ok_w and ok_c ~= false then
          sub._cache_dir = dir
          prune_sub_cache_once(dir, ttl_days)
          return dir
        end
      end
    end
  end

  return nil
end

local function build_embedded_cache_key(media_path, track)
  local resolved = resolve_external_path(media_path)
  local finfo = (not resolved:match("^https?://")) and utils.file_info(resolved) or nil
  local raw_size = mp.get_property_native("file-size") or (finfo and finfo.size)
  local size_str = (type(raw_size) == "number" and raw_size >= 0) and string.format("%.0f", raw_size) or ""
  local mtime_str = (finfo and type(finfo.mtime) == "number") and string.format("%.0f", finfo.mtime) or ""
  if size_str == "" and mtime_str == "" then return nil end

  return sanitize_cache_key(table.concat({
    resolved,
    size_str,
    mtime_str,
    tostring(track["ff-index"]),
    tostring(track.codec or ""),
    tostring(track.lang or ""),
    tostring(track.title or ""),
  }, "|"))
end

local function read_sub_cache(cache_key, ttl_days)
  if not cache_key or ttl_days <= 0 then return nil end
  local dir = resolve_sub_cache_dir(ttl_days)
  if not dir then return nil end

  local cache_path = utils.join_path(dir, "sub-" .. hash_cache_key(cache_key) .. ".ass")
  local f = io.open(cache_path, "rb")
  if not f then return nil end
  local raw = f:read("*a")
  f:close()

  if type(raw) ~= "string" or raw == "" then
    os.remove(cache_path)
    return nil
  end

  local nl = raw:find("\n", 1, true)
  if not nl then
    os.remove(cache_path)
    return nil
  end

  local header = raw:sub(1, nl - 1):gsub("\r$", "")
  local cached_at_str, stored_key = header:match("^;LR_CACHE_V1|(%d+)|(.*)$")
  local cached_at = tonumber(cached_at_str)
  if not cached_at or not stored_key then
    os.remove(cache_path)
    return nil
  end
  if stored_key ~= cache_key then
    return nil
  end
  if (os.time() - cached_at) > (ttl_days * 86400) then
    os.remove(cache_path)
    return nil
  end

  local body = raw:sub(nl + 1)
  local cues = sub.parse_ass(body)
  if #cues == 0 then
    os.remove(cache_path)
    return nil
  end
  return cues
end

local function write_sub_cache(cache_key, ass_text, ttl_days)
  if not cache_key or ttl_days <= 0 or type(ass_text) ~= "string" or ass_text == "" or #ass_text > SUB_CACHE_MAX_BYTES then
    return
  end
  local dir = resolve_sub_cache_dir(ttl_days)
  if not dir then return end

  local cache_path = utils.join_path(dir, "sub-" .. hash_cache_key(cache_key) .. ".ass")
  sub._tmp_seq = (sub._tmp_seq or 0) + 1
  local tmp_path = cache_path .. ".tmp." .. tostring(os.time()) .. "." .. tostring(sub._tmp_seq)
  local f = io.open(tmp_path, "wb")
  if not f then return end

  local payload = ";LR_CACHE_V1|" .. tostring(os.time()) .. "|" .. cache_key .. "\n" .. ass_text
  local ok_w = f:write(payload)
  local ok_c = f:close()
  if ok_w and ok_c ~= false then
    os.remove(cache_path)
    local ok_r = os.rename(tmp_path, cache_path)
    if not ok_r then
      os.remove(tmp_path)
    end
  else
    os.remove(tmp_path)
  end
end

local function run_ffmpeg_ass(args, callback, cache_key, ttl_days)
  mp.command_native_async({
    name = "subprocess",
    args = args,
    capture_stdout = true,
    capture_stderr = true,
    playback_only = true,
  }, function(success, result, error_str)
    if not success or not result or result.status ~= 0 then
      local err = (result and trim(result.stderr or "")) or error_str or "ffmpeg subtitle extraction failed"
      callback(false, {}, err, false)
      return
    end
    local stdout = result.stdout or ""
    local cues = sub.parse_ass(stdout)
    if #cues == 0 then
      callback(false, {}, "Extracted subtitle stream contained no dialogue cues.", false)
      return
    end
    if cache_key then
      write_sub_cache(cache_key, stdout, ttl_days)
    end
    callback(true, cues, nil, false)
  end)
end

function sub.extract_track(track, callback)
  if not track then
    callback(false, {}, "No subtitle track selected.", false)
    return
  end

  if track.external and track["external-filename"] and track["external-filename"] ~= "" then
    local resolved = resolve_external_path(track["external-filename"])
    if not resolved:match("^https?://") then
      local f = io.open(resolved, "rb")
      if f then
        local data = f:read("*a")
        f:close()
        if data and data ~= "" and not is_utf16_or_binary(data) then
          local ext = resolved:match("%.([^./\\]+)$")
          local cues = sub.parse_auto(data, ext and ext:lower() or nil)
          if #cues > 0 then
            callback(true, cues, nil, false)
            return
          end
        end
      end
    end

    -- Fallback for UTF-8 paths outside Windows ANSI codepage, UTF-16 BOM files, or URLs
    run_ffmpeg_ass({
      resolve_ffmpeg_path(), "-v", "error", "-i", resolved, "-f", "ass", "-",
    }, callback)
    return
  end

  local ff_index = track["ff-index"]
  if ff_index == nil then
    callback(false, {}, "Embedded subtitle track has no ff-index.", false)
    return
  end

  local media_path = mp.get_property("path") or ""
  if media_path == "" then
    callback(false, {}, "No active media path.", false)
    return
  end

  local ttl_days = get_sub_cache_days()
  local cache_key = (ttl_days > 0) and build_embedded_cache_key(media_path, track) or nil
  if cache_key then
    local cached_cues = read_sub_cache(cache_key, ttl_days)
    if cached_cues then
      msg.verbose("Loaded subtitle track from local cache (" .. tostring(#cached_cues) .. " cues)")
      callback(true, cached_cues, nil, true)
      return
    end
  end

  run_ffmpeg_ass({
    resolve_ffmpeg_path(), "-v", "error", "-i", media_path,
    "-map", "0:" .. tostring(ff_index), "-f", "ass", "-",
  }, callback, cache_key, ttl_days)
end

---------------------------------------------------------------------------
-- Track & language helpers (never reactive, read only on explicit menu open)
---------------------------------------------------------------------------
local function get_text_sub_tracks()
  local raw = mp.get_property_native("track-list") or {}
  local tracks = {}
  for i = 1, #raw do
    local t = raw[i]
    if t.type == "sub" and not BITMAP_SUB_CODECS[tostring(t.codec or ""):lower()] then
      tracks[#tracks + 1] = t
    end
  end
  return tracks
end

local function format_track_label(t)
  if not t then return "None" end
  local parts = { "#" .. tostring(t.id or "?") }
  if t.lang and t.lang ~= "" then parts[#parts + 1] = "[" .. t.lang .. "]" end
  if t.title and t.title ~= "" then
    parts[#parts + 1] = utf8x.truncate(t.title, 28)
  elseif t.external then
    parts[#parts + 1] = "External"
  else
    parts[#parts + 1] = tostring(t.codec or "sub")
  end
  return table.concat(parts, " ")
end

local function map_track_lang_to_lingua_id(track_lang, languages, fallback_id)
  if type(track_lang) == "string" and track_lang ~= "" and #languages > 0 then
    local norm = trim(track_lang):lower():gsub("_", "-")
    local base = norm:match("^([^%-]+)") or norm
    local mapped2 = ISO3_TO_ISO2[base] or base
    for i = 1, #languages do
      local l = languages[i]
      local lcode = tostring(l.code or ""):lower():gsub("_", "-")
      local lbase = lcode:match("^([^%-]+)") or lcode
      if lcode == norm or lbase == mapped2 or lbase == base then
        return l.languageId
      end
    end
  end
  if fallback_id and fallback_id > 0 then
    for i = 1, #languages do
      if languages[i].languageId == fallback_id then
        return fallback_id
      end
    end
  end
  return #languages > 0 and languages[1].languageId or nil
end

local function find_language_by_id(id)
  for i = 1, #state.languages do
    if state.languages[i].languageId == id then
      return state.languages[i], i
    end
  end
  return nil, nil
end

---------------------------------------------------------------------------
-- Cue lookup & word cache helpers
---------------------------------------------------------------------------
local function find_cues_at_time(cues_list, t)
  if not t or not cues_list or #cues_list == 0 then return {} end
  local active = {}
  for i = 1, #cues_list do
    local c = cues_list[i]
    if t >= c.startSeconds and t <= c.endSeconds then
      active[#active + 1] = i
    elseif c.startSeconds > t then
      break
    end
  end
  return active
end

local function resolve_cue_token_state(tok)
  if not tok.isWord then return tok end
  local key = tok.term or ""
  if key ~= "" and state.word_cache[key] then
    local cached = state.word_cache[key]
    return {
      text = tok.text,
      term = key,
      isWord = true,
      wordId = cached.wordId or tok.wordId,
      status = cached.status ~= nil and cached.status or tok.status,
      translation = cached.translation ~= nil and cached.translation or tok.translation,
    }
  end
  return tok
end

local function build_word_cache_from_cues(cues)
  state.word_cache = {}
  for i = 1, #cues do
    local toks = cues[i].tokens or {}
    for j = 1, #toks do
      local tok = toks[j]
      if tok.isWord and tok.term and tok.term ~= "" then
        local existing = state.word_cache[tok.term]
        if not existing or ((tok.status or 0) > (existing.status or 0)) then
          state.word_cache[tok.term] = {
            wordId = tok.wordId,
            status = tok.status or 0,
            translation = tok.translation,
          }
        end
      end
    end
  end
end

---------------------------------------------------------------------------
-- Toast notifications & listening / progress sync
---------------------------------------------------------------------------
local function show_toast(text, duration)
  state.toast_text = text
  if state.toast_timer then
    state.toast_timer:kill()
    state.toast_timer = nil
  end
  if text and text ~= "" then
    state.toast_timer = mp.add_timeout(duration or 3.0, function()
      state.toast_text = nil
      state.toast_timer = nil
      render_all()
    end)
  end
  render_all()
end

local function get_listening_credit_multiplier()
  local m = tonumber(opts.listening_credit_multiplier)
  if not m or m ~= m or m < 0 then
    return 1.0
  end
  if m > 10 then
    return 10.0
  end
  return m
end

local function accumulate_listening_now()
  if not state.active or not state.is_playing or not state.play_wall_start then
    return
  end
  local now = mp.get_time()
  local delta = now - state.play_wall_start
  state.play_wall_start = now
  if delta > 0 then
    -- Cap single tick at 1 hour in case system slept
    local clamped = math.min(delta, 3600)
    state.accumulated_seconds = state.accumulated_seconds + clamped
    state.credit_accumulated_seconds = state.credit_accumulated_seconds + (clamped * get_listening_credit_multiplier())
  end
end

local function next_client_event_id(text_id)
  state.event_seq = state.event_seq + 1
  return string.format("mpv-%d-%d-%d-%04d",
    text_id or 0,
    os.time(),
    state.event_seq,
    math.random(0, 9999))
end

local function get_episode_duration_seconds()
  local dur = mp.get_property_native("duration")
  if type(dur) == "number" and dur > 0 then
    return dur
  end
  if #state.cues > 0 then
    local last_end = state.cues[#state.cues].endSeconds
    if type(last_end) == "number" and last_end > 0 then
      return last_end
    end
  end
  return nil
end

local function flush_listening_and_progress(force_progress, sync_mode)
  if not state.active or not state.text_id or not state.language_id then
    return
  end

  local req_opts = sync_mode
    and { playback_only = false, sync = true, timeout = 3 }
    or { playback_only = false }

  accumulate_listening_now()
  local played_seconds = math.floor(state.accumulated_seconds)
  local credited_seconds = math.floor(state.credit_accumulated_seconds)
  local dur = get_episode_duration_seconds()
  local has_lesson = dur and dur > 0 and state.study_revision ~= "" and #state.study_revision == 64

  if credited_seconds >= 1 or (has_lesson and played_seconds >= 1) then
    if credited_seconds >= 1 then
      state.credit_accumulated_seconds = state.credit_accumulated_seconds - credited_seconds
    end
    local body = {
      languageId = state.language_id,
      durationSeconds = math.max(0, credited_seconds),
      clientEventId = next_client_event_id(state.text_id),
    }
    if has_lesson and played_seconds >= 1 then
      state.accumulated_seconds = state.accumulated_seconds - played_seconds
      body.lesson = {
        textId = state.text_id,
        sourceRevision = state.study_revision,
        playedSeconds = played_seconds,
        audioDurationSeconds = dur,
      }
    elseif not has_lesson and played_seconds >= 1 then
      state.accumulated_seconds = state.accumulated_seconds - played_seconds
    end
    net.request("POST", "/api/activity/logListening", body, req_opts, function(ok, _, _, err)
      if not ok then
        msg.warn("Listening sync failed: " .. tostring(err))
      end
    end)
  end

  local pos = mp.get_property_native("time-pos")
  if type(pos) ~= "number" or pos < 0 then
    pos = state.last_known_pos
  end
  if type(pos) == "number" and pos >= 0 then
    local moved = not state.last_progress_pos or math.abs(pos - state.last_progress_pos) >= 1.0
    if force_progress or moved then
      state.last_progress_pos = pos
      net.request("PUT", "/api/activity/audiolessonprogress", {
        textId = state.text_id,
        currentPosition = pos,
        clientUpdatedAt = os.date("!%Y-%m-%dT%H:%M:%SZ"),
      }, req_opts, function(ok, _, _, err)
        if not ok then
          msg.warn("Progress sync failed: " .. tostring(err))
        end
      end)
    end
  end
end

local function restore_native_subs()
  if state.saved_sub_vis ~= nil then
    mp.set_property_native("sub-visibility", state.saved_sub_vis)
    state.saved_sub_vis = nil
  end
  if state.saved_sec_sub_vis ~= nil then
    mp.set_property_native("secondary-sub-visibility", state.saved_sec_sub_vis)
    state.saved_sec_sub_vis = nil
  end
end

local function suppress_native_subs()
  if state.saved_sub_vis == nil then
    state.saved_sub_vis = mp.get_property_native("sub-visibility")
  end
  if state.saved_sec_sub_vis == nil then
    state.saved_sec_sub_vis = mp.get_property_native("secondary-sub-visibility")
  end
  mp.set_property_native("sub-visibility", false)
  mp.set_property_native("secondary-sub-visibility", false)
end

local function set_osc_suppressed(hide, force)
  if not opts.hide_osc_during_session then return end
  if hide then
    if force or not state.osc_suppressed then
      state.osc_suppressed = true
      mp.commandv("script-message", "osc-visibility", "never", "no-osd")
    end
  elseif state.osc_suppressed then
    state.osc_suppressed = false
    mp.commandv("script-message", "osc-visibility", "auto", "no-osd")
  end
end

local function set_window_dragging_suppressed(suppress)
  if suppress then
    if not state.window_dragging_suppressed then
      local cur = mp.get_property_native("window-dragging")
      state.saved_window_dragging = cur
      state.window_dragging_suppressed = true
      if cur ~= false then
        mp.set_property_native("window-dragging", false)
      end
    end
  elseif state.window_dragging_suppressed then
    state.window_dragging_suppressed = false
    if state.saved_window_dragging ~= nil and state.saved_window_dragging ~= false then
      mp.set_property_native("window-dragging", state.saved_window_dragging)
    end
    state.saved_window_dragging = nil
  end
end

local function cancel_text_input()
  state.text_input_seq = (state.text_input_seq or 0) + 1
  if state.text_input_timer then
    state.text_input_timer:kill()
    state.text_input_timer = nil
  end
  if state.text_input_active then
    state.text_input_active = false
    if input and type(input.terminate) == "function" then
      pcall(input.terminate)
    end
  end
end

local function reset_active_session_fields()
  if state.sync_timer then
    state.sync_timer:kill()
    state.sync_timer = nil
  end
  cancel_text_input()
  state.session_gen = state.session_gen + 1
  state.active = false
  state.live_fallback = false
  state.text_id = nil
  state.title = ""
  state.study_revision = ""
  state.cues = {}
  state.ref_track_id = nil
  state.ref_cues = {}
  state.word_cache = {}
  state.manually_graded = {}
  state.term_save_seq = {}
  state.term_status_seq = {}
  state.next_save_seq = 0
  state.appending_terms = {}
  state.current_cue_idx = nil
  state.current_ref_key = ""
  state.hover_cue_idx = nil
  state.hover_tok_idx = nil
  state.hover_in_sub_zone = false
  state.hover_button_idx = nil
  state.token_rects = {}
  state.sub_zone_rect = nil
  state.popup = nil
  state.popup_rect = nil
  state.drag = nil
  state.pause_at_cue_end = false
  state.cue_end_paused_idx = nil
  state.is_playing = false
  state.play_wall_start = nil
  state.accumulated_seconds = 0
  state.credit_accumulated_seconds = 0
  state.last_progress_pos = nil
  state.last_known_pos = nil
  state.last_cue_seek_idx = nil
  state.last_cue_seek_wall = 0
  state.last_cue_seek_target = nil
  state.last_cue_seek_origin = nil
end

local function stop_session(reason_toast, sync_flush)
  state.sync_seq = state.sync_seq + 1
  if state.active then
    flush_listening_and_progress(true, sync_flush == true)
  end
  reset_active_session_fields()

  if state.paused_by_script then
    mp.set_property_native("pause", false)
    state.paused_by_script = false
    state.paused_by_hover = false
  end

  restore_native_subs()
  set_osc_suppressed(false)
  set_window_dragging_suppressed(false)
  update_keybindings()
  if reason_toast then
    show_toast(reason_toast, 3.0)
  else
    render_all()
  end
end

---------------------------------------------------------------------------
-- Background Auto-Translate
---------------------------------------------------------------------------
local function trigger_auto_translate(text_id, force_flag)
  if not text_id then return end
  local gen = state.session_gen
  show_toast("Auto-translating unknown words...", 4.0)
  net.request("POST", "/api/mpv/auto-translate", {
    textId = text_id,
    force = force_flag and true or false,
  }, { timeout = 90, playback_only = true }, function(ok, data, _, err)
    if state.session_gen ~= gen or not state.active or state.text_id ~= text_id then
      return
    end
    if not ok then
      show_toast("Auto-translate failed: " .. tostring(err), 4.0)
      return
    end
    if type(data) ~= "table" or data.skipped then
      return
    end
    local words = data.words or {}
    local updated = 0
    for i = 1, #words do
      local w = words[i]
      if w and w.term and not state.manually_graded[w.term] then
        state.word_cache[w.term] = {
          wordId = w.wordId,
          status = w.status,
          translation = w.translation,
        }
        updated = updated + 1
      end
    end
    if state.popup and state.popup.term and state.word_cache[state.popup.term] then
      local cached = state.word_cache[state.popup.term]
      if not state.manually_graded[state.popup.term] then
        state.popup.status = cached.status or state.popup.status
      end
      if cached.translation and cached.translation ~= "" then
        state.popup.translation = cached.translation
      end
    end
    local suffix = data.capped and " (capped at 200)" or ""
    if updated > 0 then
      show_toast(string.format("Auto-translated %d words%s", updated, suffix), 3.0)
    elseif force_flag then
      show_toast("No new words needed translation.", 2.5)
    else
      render_all()
    end
  end)
end

---------------------------------------------------------------------------
-- Word / Phrase Lookup, Sentence Translation, AI Gloss, & Safe Grading
---------------------------------------------------------------------------
local function should_pause_on_click()
  if opts.pause_on_click == "yes" or opts.pause_on_click == true then
    return true
  elseif opts.pause_on_click == "no" or opts.pause_on_click == false then
    return false
  end
  return state.server_prefs.pauseOnWordClick == true
end

local function ensure_script_pause(from_hover)
  local currently_paused = mp.get_property_native("pause")
  if not currently_paused then
    mp.set_property_native("pause", true)
    state.paused_by_script = true
    state.paused_by_hover = from_hover and true or false
  end
end

local function release_script_pause_if_owned()
  if state.paused_by_script then
    mp.set_property_native("pause", false)
    state.paused_by_script = false
    state.paused_by_hover = false
  end
end

close_popup = function()
  cancel_text_input()
  state.popup = nil
  state.popup_rect = nil
  state.drag = nil
  state.hover_button_idx = nil
  if not state.menu_open and not (opts.pause_on_hover and state.hover_in_sub_zone) then
    release_script_pause_if_owned()
  end
  update_keybindings()
  render_all()
end

local function split_translation_parts(s)
  local parts = {}
  local part = {}
  local depth = 0
  for i = 1, #s do
    local ch = s:sub(i, i)
    if ch == "(" then
      depth = depth + 1
      part[#part + 1] = ch
    elseif ch == ")" and depth > 0 then
      depth = depth - 1
      part[#part + 1] = ch
    elseif depth == 0 and (ch == "," or ch == ";") then
      parts[#parts + 1] = trim(table.concat(part))
      part = {}
    else
      part[#part + 1] = ch
    end
  end
  parts[#parts + 1] = trim(table.concat(part))
  return parts
end

local function append_translation(existing, candidate)
  local cleaned_existing = trim(existing or ""):gsub("[,;%s]+$", "")
  local trimmed_candidate = trim(candidate or "")
  if trimmed_candidate == "" then return nil end
  if cleaned_existing == "" then return trimmed_candidate end

  local parts = split_translation_parts(utf8x.lower(cleaned_existing))
  local cand_parts = split_translation_parts(utf8x.lower(trimmed_candidate))
  for idx = 1, #parts - #cand_parts + 1 do
    local matched = true
    for offset = 1, #cand_parts do
      if parts[idx + offset - 1] ~= cand_parts[offset] then
        matched = false
        break
      end
    end
    if matched then
      return nil
    end
  end

  return cleaned_existing .. ", " .. trimmed_candidate
end

local function fetch_lookup(mode, include_sentence)
  if not state.popup or not state.language_id then return end
  local p = state.popup
  local cue = state.cues[p.cue_idx]
  local sentence_ctx = cue and cue.text:gsub("\r?\n", " ") or state.live_sub_text:gsub("\r?\n", " ")
  local gen = state.session_gen
  local target_term = p.term
  local target_popup = p
  local effective_mode = mode or "word"
  if effective_mode == "context" and p.appending then
    return
  end
  local has_existing_trans = (type(p.translation) == "string" and trim(p.translation) ~= "")
  local sentence_only = (include_sentence == true and effective_mode == "word" and has_existing_trans)

  local req_seq = nil
  local req_sent_seq = nil
  if sentence_only then
    p.sent_seq = (p.sent_seq or 0) + 1
    req_sent_seq = p.sent_seq
    p.loading_sentence = true
    p.error = nil
  else
    p.lookup_seq = (p.lookup_seq or 0) + 1
    req_seq = p.lookup_seq
    p.loading = true
    p.error = nil
  end
  render_all()

  net.request("POST", "/api/mpv/lookup", {
    languageId = state.language_id,
    term = target_term,
    sentenceContext = sentence_ctx ~= "" and sentence_ctx or nil,
    mode = sentence_only and "sentence_only" or effective_mode,
    includeSentenceTranslation = include_sentence and true or false,
  }, { timeout = 30, playback_only = true }, function(ok, data, _, err)
    if state.session_gen ~= gen or state.popup ~= target_popup then
      return
    end
    if sentence_only then
      if target_popup.sent_seq ~= req_sent_seq then
        return
      end
      target_popup.loading_sentence = false
      if not ok or type(data) ~= "table" then
        target_popup.error = tostring(err or "Lookup failed")
        render_all()
        return
      end
      if type(data.sentenceTranslation) == "string" and data.sentenceTranslation ~= "" then
        target_popup.sentence_translation = data.sentenceTranslation
      end
      render_all()
      return
    end

    if target_popup.lookup_seq ~= req_seq then
      return
    end
    target_popup.loading = false
    if not ok or type(data) ~= "table" then
      target_popup.error = tostring(err or "Lookup failed")
      render_all()
      return
    end
    if type(data.translation) == "string" and data.translation ~= "" then
      target_popup.translation = data.translation
      if effective_mode ~= "context" then
        local cache_key = (target_popup.term and target_popup.term ~= "") and target_popup.term or target_term
        local existing = state.word_cache[cache_key]
        local is_saved_or_graded = state.manually_graded[cache_key] == true
          or (existing ~= nil and (existing.status or 0) >= 1)
          or ((target_popup.status or 0) >= 1)
        if not is_saved_or_graded then
          if not existing then
            state.word_cache[cache_key] = {
              status = 0,
              translation = data.translation,
            }
          elseif existing.translation == nil or trim(existing.translation) == "" then
            existing.translation = data.translation
          end
        end
      end
    end
    if type(data.provider) == "string" and data.provider ~= "" then
      target_popup.provider = data.provider
    end
    if type(data.sentenceTranslation) == "string" and data.sentenceTranslation ~= "" then
      target_popup.sentence_translation = data.sentenceTranslation
    end
    render_all()
  end)
end

local function open_word_popup(cue_idx, start_idx, end_idx, anchor_idx)
  local cue = state.cues[cue_idx]
  if not cue then return end
  local toks = cue.tokens or {}
  local true_anchor = anchor_idx or start_idx
  if start_idx > end_idx then
    start_idx, end_idx = end_idx, start_idx
  end
  start_idx = math.max(1, start_idx)
  end_idx = math.min(#toks, end_idx)
  if start_idx > end_idx then return end

  local word_count = 0
  local first_word_idx = nil
  for idx = start_idx, end_idx do
    local t = toks[idx]
    if t and t.isWord then
      word_count = word_count + 1
      if word_count == 1 then
        first_word_idx = idx
      end
    end
  end
  if word_count == 0 then return end
  if word_count > 1 then
    local word_parts = {}
    local joined_preview = ""
    local clamped_end = nil
    for idx = start_idx, end_idx do
      local t = toks[idx]
      if t and t.isWord then
        local part = trim(t.text)
        if part ~= "" then
          local next_str = (#word_parts == 0) and part or (joined_preview .. " " .. part)
          if #word_parts >= 1 and utf8x.len(next_str) > 100 then
            break
          end
          word_parts[#word_parts + 1] = part
          joined_preview = next_str
          clamped_end = idx
        end
      end
    end
    if not clamped_end then return end
    end_idx = clamped_end
    if #word_parts == 1 then
      word_count = 1
      first_word_idx = clamped_end
    end
  end
  if word_count == 1 then
    start_idx = first_word_idx
    end_idx = first_word_idx
    true_anchor = first_word_idx
  else
    if true_anchor < start_idx then true_anchor = start_idx end
    if true_anchor > end_idx then true_anchor = end_idx end
  end

  local term = ""
  local status = 0
  local word_id = nil
  local translation = nil
  local provider = nil

  if start_idx == end_idx then
    local resolved = resolve_cue_token_state(toks[start_idx])
    if not resolved.isWord then return end
    term = resolved.term ~= "" and resolved.term or resolved.text
    status = resolved.status or 0
    word_id = resolved.wordId
    translation = resolved.translation
    if translation and translation ~= "" then
      provider = "cached"
    end
  else
    local word_parts = {}
    for idx = start_idx, end_idx do
      local t = toks[idx]
      if t and t.isWord then
        local part = trim(t.text)
        if part ~= "" then
          word_parts[#word_parts + 1] = part
        end
      end
    end
    local joined = table.concat(word_parts, " ")
    if joined == "" then return end
    if utf8x.len(joined) > 100 then
      local cps = utf8x.codepoints(joined)
      local trimmed_out = {}
      for c_i = 1, 100 do
        trimmed_out[c_i] = utf8x.encode_cp(cps[c_i])
      end
      joined = trim(table.concat(trimmed_out))
    end
    term = utf8x.lower(joined)
    local cached = state.word_cache[term]
    if cached then
      status = cached.status or 0
      word_id = cached.wordId
      translation = cached.translation
      if translation and translation ~= "" then provider = "cached" end
    end
  end

  if should_pause_on_click() then
    ensure_script_pause(false)
  end

  state.hover_button_idx = nil
  state.popup = {
    cue_idx = cue_idx,
    anchor_idx = true_anchor,
    start_idx = start_idx,
    end_idx = end_idx,
    term = term,
    word_id = word_id,
    status = status,
    translation = translation,
    saved_translation = (translation and translation ~= "") and translation or nil,
    provider = provider,
    sentence_translation = nil,
    loading = false,
    loading_sentence = false,
    appending = state.appending_terms[term] == true,
    lookup_seq = 0,
    sent_seq = 0,
    error = nil,
    buttons = {},
  }
  update_keybindings()
  render_all()

  if (not translation or translation == "") and state.server_prefs.autoTranslateWords ~= false and not state.appending_terms[term] then
    fetch_lookup("word", false)
  end
end

local function adjust_phrase_selection(delta)
  if not state.popup then return end
  local cue = state.cues[state.popup.cue_idx]
  if not cue or not cue.tokens then return end
  local toks = cue.tokens
  local s_idx = state.popup.start_idx
  local e_idx = state.popup.end_idx

  if delta > 0 then
    local next_idx = e_idx + 1
    while next_idx <= #toks and not toks[next_idx].isWord do
      next_idx = next_idx + 1
    end
    if next_idx > #toks then return end
    -- Check 100-char ceiling (codepoints, matching Word.cs StringLength)
    local parts = {}
    for k = s_idx, next_idx do
      if toks[k].isWord then parts[#parts + 1] = trim(toks[k].text) end
    end
    if utf8x.len(table.concat(parts, " ")) > 100 then
      show_toast("Phrase limit is 100 characters.", 2.0)
      return
    end
    e_idx = next_idx
  else
    if e_idx <= s_idx then return end
    local prev_idx = e_idx - 1
    while prev_idx >= s_idx and not toks[prev_idx].isWord do
      prev_idx = prev_idx - 1
    end
    if prev_idx < s_idx then return end
    e_idx = prev_idx
  end

  open_word_popup(state.popup.cue_idx, s_idx, e_idx, state.popup.anchor_idx)
end

local function apply_saved_phrase_to_cues(phrase_term, status, word_id, translation)
  if not phrase_term or not phrase_term:find(" ", 1, true) or state.live_fallback then
    return
  end
  local phrase_keys = {}
  for part in utf8x.lower(phrase_term):gmatch("%S+") do
    phrase_keys[#phrase_keys + 1] = part
  end
  if #phrase_keys < 2 then return end

  local key_count = #phrase_keys
  for c_idx = 1, #state.cues do
    local cue = state.cues[c_idx]
    local toks = cue and cue.tokens
    if toks and #toks >= 1 then
      local new_toks = {}
      local old_to_new = {}
      local changed = false
      local i = 1
      local n = #toks
      while i <= n do
        local last_idx = i
        local cursor = i
        local k = 1
        while k <= key_count and cursor <= n do
          local tk = toks[cursor]
          if k > 1 then
            while cursor <= n and toks[cursor] and not toks[cursor].isWord and trim(toks[cursor].text) == "" do
              cursor = cursor + 1
            end
            tk = toks[cursor]
          end
          if not tk or not tk.isWord then
            break
          end
          local sub_matched = true
          local saw_sub = false
          for sub_w in utf8x.lower(tk.text):gmatch("%S+") do
            saw_sub = true
            if k > key_count or sub_w ~= phrase_keys[k] then
              sub_matched = false
              break
            end
            k = k + 1
          end
          if not saw_sub or not sub_matched then
            break
          end
          last_idx = cursor
          if k <= key_count then
            cursor = cursor + 1
          end
        end
        local matched = (k == key_count + 1)

        if matched then
          local span_parts = {}
          for m = i, last_idx do
            span_parts[#span_parts + 1] = toks[m].text or ""
          end
          local new_idx = #new_toks + 1
          new_toks[new_idx] = {
            text = table.concat(span_parts),
            term = phrase_term,
            isWord = true,
            wordId = word_id,
            status = status,
            translation = translation,
          }
          for m = i, last_idx do
            old_to_new[m] = new_idx
          end
          changed = true
          i = last_idx + 1
        else
          local new_idx = #new_toks + 1
          new_toks[new_idx] = toks[i]
          old_to_new[i] = new_idx
          i = i + 1
        end
      end

      if changed then
        cue.tokens = new_toks
        if state.popup and state.popup.cue_idx == c_idx then
          state.popup.start_idx = old_to_new[state.popup.start_idx] or state.popup.start_idx
          state.popup.end_idx = old_to_new[state.popup.end_idx] or state.popup.end_idx
          state.popup.anchor_idx = old_to_new[state.popup.anchor_idx] or state.popup.anchor_idx
        end
        if state.hover_cue_idx == c_idx then
          state.hover_tok_idx = nil
        end
      end
    end
  end
end

local function next_term_save_seq(term)
  state.next_save_seq = state.next_save_seq + 1
  local seq = state.next_save_seq
  state.term_save_seq[term] = seq
  return seq
end

local function apply_word_save_response(term, gen, data, fallback_status, save_seq, accept_server_status)
  if state.session_gen ~= gen or type(data) ~= "table" or not data.wordId then
    return
  end
  local cur = state.word_cache[term] or {}
  cur.wordId = data.wordId
  local canon = (type(data.term) == "string" and trim(data.term) ~= "") and trim(data.term) or nil
  local is_latest = (save_seq == nil or state.term_save_seq[term] == save_seq)
  if is_latest and canon and canon ~= term and save_seq and (state.term_save_seq[canon] or 0) > save_seq then
    is_latest = false
  end
  if not is_latest then
    state.word_cache[term] = cur
    if state.popup and (state.popup.term == term or (canon and state.popup.term == canon)) and not state.popup.word_id then
      state.popup.word_id = data.wordId
    end
    return
  end

  local canon_cur = (canon and canon ~= term) and state.word_cache[canon] or nil
  local server_status = (type(data.status) == "number" and data.status >= 1) and data.status or nil
  local term_explicit = (state.term_status_seq[term] or 0) > 0
  local canon_explicit = (canon ~= nil and canon ~= term and (state.term_status_seq[canon] or 0) > 0)
  local has_explicit_grade = term_explicit or canon_explicit
  local apply_status = server_status ~= nil
    and not (canon_explicit and not term_explicit)
    and (cur.status == nil or cur.status == 0 or (accept_server_status == true and not has_explicit_grade))
  local status_changed = false
  local resolved_status = nil
  if apply_status then
    status_changed = (cur.status ~= server_status)
    cur.status = server_status
    resolved_status = server_status
  elseif canon_explicit and not term_explicit and accept_server_status == true
    and canon_cur and type(canon_cur.status) == "number" and canon_cur.status >= 1 then
    status_changed = (cur.status ~= canon_cur.status)
    cur.status = canon_cur.status
    resolved_status = canon_cur.status
  elseif cur.status == nil then
    cur.status = fallback_status
  end
  local saved_translation = (type(data.translation) == "string" and data.translation ~= "") and data.translation or nil
  if saved_translation then
    cur.translation = saved_translation
  end
  state.word_cache[term] = cur
  if canon then
    state.manually_graded[canon] = true
    if save_seq then
      state.term_save_seq[canon] = math.max(state.term_save_seq[canon] or 0, save_seq)
    end
    state.term_status_seq[canon] = math.max(state.term_status_seq[canon] or 0, state.term_status_seq[term] or 0)
    state.word_cache[canon] = {
      wordId = cur.wordId,
      status = cur.status or fallback_status,
      translation = cur.translation,
    }
  end
  if not state.live_fallback and (saved_translation or status_changed or (canon and canon ~= term)) then
    for ci = 1, #state.cues do
      local toks = state.cues[ci].tokens
      if toks then
        for ti = 1, #toks do
          local tk = toks[ti]
          if tk.isWord and (tk.term == term or (canon and tk.term == canon)) then
            if canon then tk.term = canon end
            tk.wordId = data.wordId
            if resolved_status then tk.status = resolved_status end
            if saved_translation then tk.translation = saved_translation end
          end
        end
      end
    end
  end
  local popup_changed = false
  if state.popup and (state.popup.term == term or (canon and state.popup.term == canon)) then
    state.popup.word_id = data.wordId
    if resolved_status then
      state.popup.status = resolved_status
    end
    if saved_translation then
      state.popup.translation = saved_translation
      state.popup.saved_translation = saved_translation
      if not state.popup.provider or state.popup.provider == "" then
        state.popup.provider = "cached"
      end
    end
    if canon then
      state.popup.term = canon
    end
    popup_changed = true
  end
  if popup_changed or saved_translation or status_changed then
    render_all()
  end
end

local function grade_active_word(new_status)
  local term = nil
  local cue_idx = state.current_cue_idx
  local existing_translation = nil

  if state.popup then
    term = state.popup.term
    cue_idx = state.popup.cue_idx
    existing_translation = state.popup.translation
  elseif state.hover_cue_idx and state.hover_tok_idx then
    local cue = state.cues[state.hover_cue_idx]
    local tok = cue and cue.tokens and cue.tokens[state.hover_tok_idx]
    if tok and tok.isWord then
      local resolved = resolve_cue_token_state(tok)
      term = resolved.term ~= "" and resolved.term or resolved.text
      cue_idx = state.hover_cue_idx
      existing_translation = resolved.translation
    end
  end

  if not term or term == "" or not state.text_id then return end

  local cached = state.word_cache[term]
  if (not existing_translation or existing_translation == "") and cached and cached.translation ~= "" then
    existing_translation = cached.translation
  end

  -- 0ms optimistic update
  local save_seq = next_term_save_seq(term)
  state.term_status_seq[term] = save_seq
  state.manually_graded[term] = true
  state.word_cache[term] = {
    wordId = cached and cached.wordId or (state.popup and state.popup.word_id) or nil,
    status = new_status,
    translation = existing_translation,
  }
  if state.popup and state.popup.term == term then
    state.popup.status = new_status
  end
  apply_saved_phrase_to_cues(term, new_status, state.word_cache[term].wordId, existing_translation)
  render_all()

  local cue = cue_idx and state.cues[cue_idx]
  local sentence = cue and cue.text:gsub("\r?\n", " ") or ""

  local payload = {
    textId = state.text_id,
    term = term,
    status = new_status,
    sentence = sentence ~= "" and sentence or nil,
    replaceExisting = true,
  }
  -- CRITICAL: Omit translation unless non-empty so WordsController never deletes saved DB translations.
  if type(existing_translation) == "string" and trim(existing_translation) ~= "" then
    payload.translation = trim(existing_translation)
  end

  local gen = state.session_gen
  net.request("POST", "/api/words", payload, { playback_only = false }, function(ok, data, _, err)
    if not ok then
      show_toast("Failed to save word: " .. tostring(err), 3.5)
      return
    end
    apply_word_save_response(term, gen, data, new_status, save_seq, false)
  end)
end

local function save_term_translation(term, cue_idx, new_translation, provider_label, allow_clear)
  new_translation = trim(new_translation or "")
  local clearing = (allow_clear == true and new_translation == "")
  if not term or term == "" or (new_translation == "" and not clearing) then return end

  local cached = state.word_cache[term]
  local popup_match = state.popup and state.popup.term == term
  local base_status = (cached and cached.status) or (popup_match and state.popup.status) or 0
  local status = clearing and base_status or ((base_status >= 1) and base_status or 1)
  local word_id = (cached and cached.wordId) or (popup_match and state.popup.word_id) or nil
  local save_seq = next_term_save_seq(term)

  state.manually_graded[term] = true
  state.word_cache[term] = {
    wordId = word_id,
    status = status,
    translation = new_translation,
  }
  if popup_match then
    state.popup.translation = clearing and nil or new_translation
    state.popup.saved_translation = clearing and nil or new_translation
    state.popup.status = status
    state.popup.provider = clearing and nil or provider_label
    state.popup.error = nil
    state.popup.loading = false
    state.popup.lookup_seq = (state.popup.lookup_seq or 0) + 1
  end
  if not clearing then
    apply_saved_phrase_to_cues(term, status, word_id, new_translation)
  end
  if not state.live_fallback then
    for ci = 1, #state.cues do
      local toks = state.cues[ci].tokens
      if toks then
        for ti = 1, #toks do
          local tk = toks[ti]
          if tk.isWord and tk.term == term then
            tk.translation = new_translation
          end
        end
      end
    end
  end
  render_all()

  if clearing then
    show_toast("Translation cleared.", 2.0)
    if not state.text_id or status < 1 then
      return
    end
  elseif not state.text_id then
    show_toast("Translation kept locally (no synced episode).", 2.5)
    return
  end

  local cue = cue_idx and state.cues[cue_idx]
  local sentence = cue and cue.text:gsub("\r?\n", " ") or ""
  local payload = {
    textId = state.text_id,
    term = term,
    status = status,
    translation = new_translation,
    translationOnly = true,
    replaceExisting = true,
    sentence = sentence ~= "" and sentence or nil,
  }

  local gen = state.session_gen
  net.request("POST", "/api/words", payload, { playback_only = false }, function(ok, data, _, err)
    if not ok then
      show_toast("Failed to save translation: " .. tostring(err), 3.5)
      return
    end
    apply_word_save_response(term, gen, data, status, save_seq, true)
  end)
end

local function fetch_ai_append()
  if not state.popup or not state.language_id then return end
  local p = state.popup
  local target_term = p.term
  local target_popup = p
  if not target_term or target_term == "" then return end
  if p.appending or state.appending_terms[target_term] then return end

  local cue_idx = p.cue_idx
  local cue = state.cues[cue_idx]
  local sentence_ctx = cue and cue.text:gsub("\r?\n", " ") or state.live_sub_text:gsub("\r?\n", " ")
  local gen = state.session_gen

  state.appending_terms[target_term] = true
  p.appending = true
  p.loading = false
  p.lookup_seq = (p.lookup_seq or 0) + 1
  p.error = nil
  render_all()

  net.request("POST", "/api/mpv/lookup", {
    languageId = state.language_id,
    term = target_term,
    sentenceContext = sentence_ctx ~= "" and sentence_ctx or nil,
    mode = "context",
    includeSentenceTranslation = false,
  }, { timeout = 30, playback_only = true }, function(ok, data, _, err)
    if state.session_gen ~= gen then
      return
    end
    local same_popup = (state.popup == target_popup) or (state.popup ~= nil and state.popup.term == target_term)
    state.appending_terms[target_term] = nil
    if same_popup and state.popup.term ~= target_term then
      state.appending_terms[state.popup.term] = nil
    end
    target_popup.appending = false
    if same_popup then
      state.popup.appending = false
    end
    if not ok or type(data) ~= "table" then
      local err_msg = tostring(err or "Lookup failed")
      if same_popup then
        state.popup.error = err_msg
        render_all()
      else
        show_toast("AI translation failed: " .. err_msg, 3.5)
      end
      return
    end
    local new_trans = trim(type(data.translation) == "string" and data.translation or "")
    if new_trans == "" then
      if same_popup then
        state.popup.error = "No AI translation found."
        render_all()
      else
        show_toast("No AI translation found.", 2.5)
      end
      return
    end
    local save_term = same_popup and state.popup.term or target_term
    local function non_empty_str(v)
      return (type(v) == "string" and trim(v) ~= "") and v or nil
    end
    local existing = (same_popup and non_empty_str(state.popup.saved_translation))
      or (state.word_cache[save_term] and non_empty_str(state.word_cache[save_term].translation))
      or (state.word_cache[target_term] and non_empty_str(state.word_cache[target_term].translation))
      or (same_popup and (state.popup.provider ~= "ai") and non_empty_str(state.popup.translation))
      or ""
    local prov = (type(data.provider) == "string" and data.provider ~= "") and data.provider or "ai"
    local combined = append_translation(existing, new_trans)
    if not combined then
      if prov ~= "ai" then
        show_toast("AI unavailable — " .. prov .. " translation already present.", 2.5)
      else
        show_toast("AI translation already present.", 2.0)
      end
      if same_popup then render_all() end
      return
    end
    if prov ~= "ai" then
      show_toast("AI unavailable — added " .. prov .. " translation.", 3.0)
    end
    save_term_translation(save_term, cue_idx, combined, (prov == "ai") and "ai" or prov)
  end)
end

local function edit_translation()
  if not state.popup or state.text_input_active then return end
  if not input or type(input.get) ~= "function" then
    show_toast("Manual edit needs mpv 0.38+ (mp.input).", 3.5)
    return
  end
  local load_console = mp.get_property_native("load-console")
  if load_console == false or (load_console == nil and mp.get_property_native("load-osd-console") == false) then
    show_toast("Manual edit needs mpv's console enabled (load-console=yes).", 3.5)
    return
  end

  local target_popup = state.popup
  local term = target_popup.term
  local cue_idx = target_popup.cue_idx
  local gen = state.session_gen
  local current_single = (target_popup.translation or ""):gsub("\r?\n", " ")

  state.text_input_seq = (state.text_input_seq or 0) + 1
  local seq = state.text_input_seq
  state.text_input_active = true
  update_keybindings()
  if should_pause_on_click() then
    ensure_script_pause(false)
  end

  local done = false
  local opened_seen = false
  local function clear_timer()
    if state.text_input_seq ~= seq then return end
    if state.text_input_timer then
      state.text_input_timer:kill()
      state.text_input_timer = nil
    end
  end
  local function finish()
    if state.text_input_seq ~= seq then return end
    clear_timer()
    state.text_input_active = false
    update_keybindings()
    render_all()
  end

  state.text_input_timer = mp.add_timeout(1.5, function()
    if state.text_input_seq ~= seq then return end
    if not done and not opened_seen then
      done = true
      if type(input.terminate) == "function" then
        pcall(input.terminate)
      end
      finish()
      show_toast("Could not open mpv text input (check load-console=yes).", 3.5)
    end
  end)

  local ok_get, get_err = pcall(input.get, {
    prompt = "Translation (" .. term .. "): ",
    default_text = current_single,
    cursor_position = #current_single + 1,
    opened = function()
      if state.text_input_seq ~= seq then return end
      opened_seen = true
      clear_timer()
    end,
    edited = function()
      if state.text_input_seq ~= seq then return end
      opened_seen = true
      clear_timer()
    end,
    submit = function(text)
      if state.text_input_seq ~= seq then return end
      if not done then
        done = true
        if type(input.terminate) == "function" then
          pcall(input.terminate)
        end
        finish()
        if state.session_gen ~= gen then return end
        local t = trim((text or ""):gsub("\r?\n", " "))
        local orig = trim(current_single)
        if t == orig then
          show_toast("Translation unchanged.", 1.5)
        else
          local save_term = (state.popup == target_popup and type(target_popup.term) == "string" and target_popup.term ~= "") and target_popup.term or term
          local save_cue_idx = (state.popup == target_popup and target_popup.cue_idx) or cue_idx
          if t == "" then
            save_term_translation(save_term, save_cue_idx, "", nil, true)
          else
            save_term_translation(save_term, save_cue_idx, t, "edited")
          end
        end
      end
    end,
    closed = function()
      if state.text_input_seq ~= seq then return end
      if not done then
        done = true
        finish()
      end
    end,
  })
  if not ok_get then
    done = true
    finish()
    show_toast("Could not open text input: " .. tostring(get_err), 3.5)
  end
end

local function step_word_status(delta)
  local current_status = 0
  if state.popup then
    current_status = state.popup.status or 0
  elseif state.hover_cue_idx and state.hover_tok_idx then
    local cue = state.cues[state.hover_cue_idx]
    local tok = cue and cue.tokens and cue.tokens[state.hover_tok_idx]
    if tok and tok.isWord then
      current_status = resolve_cue_token_state(tok).status or 0
    end
  else
    return
  end

  local next_status
  if current_status <= 0 or current_status == 6 then
    next_status = delta > 0 and 1 or 5
  else
    next_status = math.max(1, math.min(5, current_status + delta))
  end
  grade_active_word(next_status)
end

local function get_sub_delay_step()
  local s = tonumber(opts.sub_delay_step)
  if s == nil or s ~= s or s <= 0 then
    return 0.1
  end
  return math.max(0.001, math.min(s, 10.0))
end

local function normalize_delay(val)
  local n = tonumber(val)
  if n == nil or n ~= n or n == math.huge or n == -math.huge then
    return 0
  end
  local scaled = n * 1000
  local rounded = (scaled >= 0 and math.floor(scaled + 0.5) or math.ceil(scaled - 0.5)) / 1000
  if math.abs(rounded) < 0.0005 then
    return 0
  end
  return rounded
end

local function format_delay(sec)
  local d = normalize_delay(sec)
  if d == 0 then
    return "0.0s"
  end
  local abs_ms = math.floor(math.abs(d) * 1000 + 0.5)
  local sign = d > 0 and "+" or "-"
  local abs_sec = abs_ms / 1000
  if (abs_ms % 100) == 0 then
    return string.format("%s%.1fs", sign, abs_sec)
  elseif (abs_ms % 10) == 0 then
    return string.format("%s%.2fs", sign, abs_sec)
  else
    return string.format("%s%.3fs", sign, abs_sec)
  end
end

local function format_delay_toast(prefix, sec, suffix)
  local d = normalize_delay(sec)
  local dir_hint = ""
  if d > 0 then
    dir_hint = " (later)"
  elseif d < 0 then
    dir_hint = " (earlier)"
  end
  return prefix .. ": " .. format_delay(d) .. dir_hint .. (suffix or "")
end

local function clear_cue_seek_chain()
  state.last_cue_seek_idx = nil
  state.last_cue_seek_target = nil
  state.last_cue_seek_origin = nil
  state.cue_end_paused_idx = nil
end

local function set_study_sub_delay(new_val, with_toast, sync_mpv_prop)
  local norm = normalize_delay(new_val)
  state.sub_delay = norm
  clear_cue_seek_chain()
  if sync_mpv_prop ~= false then
    mp.set_property_number("sub-delay", norm)
  end
  if state.active then
    sync_cues_for_pos(nil, false, false)
    if with_toast then
      show_toast(format_delay_toast("Sub delay", norm), 1.8)
    end
  end
end

local function adjust_study_sub_delay(delta)
  local cur = mp.get_property_number("sub-delay")
  local base = normalize_delay(type(cur) == "number" and cur or (state.sub_delay or 0))
  set_study_sub_delay(base + delta, true, true)
end

local function reset_study_sub_delay()
  set_study_sub_delay(0, true, true)
end

local function set_ref_sub_delay(new_val, with_toast, sync_mpv_prop)
  local norm = normalize_delay(new_val)
  state.ref_sub_delay = norm
  if sync_mpv_prop ~= false and state.secondary_sub_delay_supported then
    mp.set_property_number("secondary-sub-delay", norm)
  end
  if state.active then
    sync_cues_for_pos(nil, false, false)
    if with_toast then
      local hint = ""
      if #state.ref_cues == 0 then
        hint = " (select Reference Sub Track in Ctrl+l)"
      elseif state.ref_mode == "hidden" then
        hint = " (hidden; press v)"
      end
      show_toast(format_delay_toast("Ref sub delay", norm, hint), 2.0)
    end
  end
end

local function adjust_ref_sub_delay(delta)
  local cur = state.secondary_sub_delay_supported and mp.get_property_number("secondary-sub-delay") or nil
  local base = normalize_delay(type(cur) == "number" and cur or (state.ref_sub_delay or 0))
  set_ref_sub_delay(base + delta, true, true)
end

local function reset_ref_sub_delay()
  set_ref_sub_delay(0, true, true)
end

local function replay_current_cue()
  local idx = (state.popup and state.popup.cue_idx) or state.current_cue_idx
  local cue = idx and state.cues[idx]
  if not cue then return end
  local target = math.max(0, cue.startSeconds + (state.sub_delay or 0) - 0.15)
  clear_cue_seek_chain()
  mp.commandv("seek", tostring(target), "absolute", "exact")
  mp.set_property_native("pause", false)
  state.paused_by_script = false
  state.paused_by_hover = false
end

local function get_cue_seek_mode()
  local m = trim(tostring(opts.cue_seek_mode or "both")):lower()
  if m == "yes" or m == "true" or m == "both" then return "both" end
  if m == "left_only" or m == "left" then return "left_only" end
  if m == "no" or m == "false" or m == "none" or m == "off" then return "off" end
  return "both"
end

local function seek_relative_plain(delta_seconds)
  clear_cue_seek_chain()
  mp.commandv("no-osd", "seek", tostring(delta_seconds), "relative")
end

local function seek_by_cue(dir)
  local fallback_step = 5
  if not state.active or state.live_fallback or not state.cues or #state.cues == 0 then
    seek_relative_plain(dir * fallback_step)
    return
  end

  local pos = mp.get_property_native("time-pos")
  if type(pos) ~= "number" then
    seek_relative_plain(dir * fallback_step)
    return
  end

  local delay = state.sub_delay or 0
  local sub_pos = pos - delay

  local function cue_is_playable(c)
    return c and ((c.endSeconds or c.startSeconds) + delay) >= 0
  end

  local max_gap = tonumber(opts.cue_seek_max_gap_seconds)
  if max_gap == nil then max_gap = 20 end
  if max_gap < 0 then max_gap = 0 end

  local now = mp.get_time()
  local candidate_idx = nil
  local gap = math.huge

  local chained = state.last_cue_seek_idx
    and (now - (state.last_cue_seek_wall or 0)) <= 0.9
    and (
      (state.last_cue_seek_target and math.abs(pos - state.last_cue_seek_target) <= 1.5)
      or (state.last_cue_seek_origin and math.abs(pos - state.last_cue_seek_origin) <= 1.5)
    )

  if chained then
    local anchor = state.last_cue_seek_idx
    candidate_idx = anchor + dir
    while candidate_idx >= 1 and candidate_idx <= #state.cues
      and (not cue_is_playable(state.cues[candidate_idx])
        or math.abs(state.cues[candidate_idx].startSeconds - state.cues[anchor].startSeconds) <= 0.05) do
      candidate_idx = candidate_idx + dir
    end
    if candidate_idx >= 1 and candidate_idx <= #state.cues and cue_is_playable(state.cues[candidate_idx]) then
      if dir < 0 then
        gap = math.max(0, state.cues[anchor].startSeconds - state.cues[candidate_idx].endSeconds)
      else
        gap = math.max(0, state.cues[candidate_idx].startSeconds - state.cues[anchor].endSeconds)
      end
    else
      candidate_idx = nil
      gap = math.huge
    end
  else
    local active_idx = nil
    local last_before_idx = nil
    local best_before_end = -math.huge
    local next_after_idx = nil

    for i = 1, #state.cues do
      local c = state.cues[i]
      if cue_is_playable(c) then
        if sub_pos >= c.startSeconds and sub_pos <= c.endSeconds then
          active_idx = i
        end
        if c.startSeconds <= sub_pos and c.endSeconds >= best_before_end then
          best_before_end = c.endSeconds
          last_before_idx = i
        end
        if not next_after_idx and c.startSeconds > (sub_pos + 0.05) then
          next_after_idx = i
        end
      end
    end

    if dir < 0 then
      if active_idx then
        local playable_start = math.max(0, state.cues[active_idx].startSeconds + delay)
        if (pos - playable_start) > 0.85 then
          candidate_idx = active_idx
          gap = 0
        else
          local prev = active_idx - 1
          while prev >= 1
            and (not cue_is_playable(state.cues[prev])
              or (state.cues[active_idx].startSeconds - state.cues[prev].startSeconds) <= 0.05) do
            prev = prev - 1
          end
          candidate_idx = (prev >= 1 and cue_is_playable(state.cues[prev])) and prev or nil
          gap = candidate_idx and math.max(0, sub_pos - state.cues[candidate_idx].endSeconds) or math.huge
        end
      else
        candidate_idx = last_before_idx
        gap = candidate_idx and math.max(0, sub_pos - state.cues[candidate_idx].endSeconds) or math.huge
      end
    else
      candidate_idx = next_after_idx
      gap = candidate_idx and math.max(0, state.cues[candidate_idx].startSeconds - sub_pos) or math.huge
    end
  end

  if candidate_idx and candidate_idx >= 1 and candidate_idx <= #state.cues and (max_gap <= 0 or gap <= max_gap) then
    local c = state.cues[candidate_idx]
    local eff_start = c.startSeconds + delay
    local dur = (c.endSeconds or c.startSeconds) - c.startSeconds
    local target = (dur > 0.06)
      and (eff_start + 0.05)
      or (eff_start + math.max(0, dur * 0.5))
    target = math.max(0, target)
    state.last_cue_seek_idx = candidate_idx
    state.last_cue_seek_wall = now
    state.last_cue_seek_target = target
    state.last_cue_seek_origin = pos
    state.cue_end_paused_idx = nil
    mp.commandv("no-osd", "seek", tostring(target), "absolute", "exact")
  else
    seek_relative_plain(dir * fallback_step)
  end
end

local function cycle_ref_mode()
  local no_ref_hint = (#state.ref_cues == 0) and " (select Reference Sub Track in Ctrl+l)" or ""
  if state.ref_mode == "peek" then
    state.ref_mode = "always"
    show_toast("Reference subs: Always Visible" .. no_ref_hint, 2.2)
  elseif state.ref_mode == "always" then
    state.ref_mode = "hidden"
    show_toast("Reference subs: Hidden", 1.8)
  else
    state.ref_mode = "peek"
    show_toast("Reference subs: Peek on Hover/Pause" .. no_ref_hint, 2.2)
  end
end

local function toggle_pause_at_cue_end()
  state.pause_at_cue_end = not state.pause_at_cue_end
  state.cue_end_paused_idx = nil
  show_toast("Pause at cue end: " .. (state.pause_at_cue_end and "ON" or "OFF"), 1.8)
end

---------------------------------------------------------------------------
-- Explicit Session Start / Re-Sync / Local Reference Switch
---------------------------------------------------------------------------
local function load_reference_track_local(track_id)
  if not track_id then
    state.ref_track_id = nil
    state.ref_cues = {}
    state.current_ref_key = ""
    if not (state.active and sync_cues_for_pos(nil, false, true)) then
      render_all()
    end
    return
  end
  local tracks = get_text_sub_tracks()
  local target_track = nil
  for i = 1, #tracks do
    if tracks[i].id == track_id then
      target_track = tracks[i]
      break
    end
  end
  if not target_track then
    state.ref_track_id = nil
    state.ref_cues = {}
    state.current_ref_key = ""
    if not (state.active and sync_cues_for_pos(nil, false, true)) then
      render_all()
    end
    return
  end
  local gen = state.session_gen
  sub.extract_track(target_track, function(ok, cues, ext_err)
    if state.session_gen ~= gen then return end
    if ok and type(cues) == "table" and #cues > 0 then
      state.ref_track_id = track_id
      state.ref_cues = cues
      if not (state.active and sync_cues_for_pos(nil, false, true)) then
        render_all()
      end
    else
      state.ref_track_id = nil
      state.ref_cues = {}
      state.current_ref_key = ""
      msg.warn("Reference track extraction failed: " .. tostring(ext_err or "empty cues"))
      show_toast("Reference sub track failed to load: " .. tostring(ext_err or "no dialogue cues"), 3.5)
    end
  end)
end

local function start_or_resync_session(draft)
  if not draft or not draft.language_id or not draft.study_track_id then
    state.menu_error = "Select both a study language and a study subtitle track."
    render_all()
    return
  end

  local tracks = get_text_sub_tracks()
  local study_track = nil
  for i = 1, #tracks do
    if tracks[i].id == draft.study_track_id then
      study_track = tracks[i]
      break
    end
  end
  if not study_track then
    state.menu_error = "Selected study subtitle track is no longer available."
    render_all()
    return
  end

  local snap = {
    language_id = draft.language_id,
    study_track_id = draft.study_track_id,
    ref_track_id = draft.ref_track_id,
    ref_mode = draft.ref_mode,
    sub_delay = draft.sub_delay,
    ref_sub_delay = draft.ref_sub_delay,
    auto_translate = draft.auto_translate,
  }

  state.sync_seq = state.sync_seq + 1
  local sync_id = state.sync_seq
  state.menu_busy = true
  state.menu_error = nil
  state.menu_status = "Extracting subtitle track..."
  render_all()

  local media_title = trim(mp.get_property("media-title") or "")
  if media_title == "" then
    media_title = trim(mp.get_property("filename/no-ext") or "Untitled mpv Session")
  end

  sub.extract_track(study_track, function(ext_ok, extracted_cues, ext_err, from_cache)
    if sync_id ~= state.sync_seq then
      return
    end
    if not ext_ok or #extracted_cues == 0 then
      -- Live sub-text fallback for unsupported/non-extractable streams
      if state.active then
        flush_listening_and_progress(true)
      end
      reset_active_session_fields()
      state.menu_busy = false
      state.live_fallback = true
      state.title = media_title
      state.language_id = snap.language_id
      local lang_obj = find_language_by_id(snap.language_id)
      state.language_code = lang_obj and lang_obj.code or ""
      state.study_track_id = snap.study_track_id
      state.ref_track_id = nil
      state.ref_mode = snap.ref_mode or "peek"
      set_study_sub_delay(snap.sub_delay, false, true)
      set_ref_sub_delay(snap.ref_sub_delay, false, true)
      state.live_sub_text = trim(mp.get_property("sub-text") or "")
      state.menu_open = false
      state.menu_status = nil
      state.menu_error = nil
      state.menu_confirm_resync = false
      state.menu_hover_row = nil
      state.menu_hover_part = nil
      if state.paused_by_menu then
        mp.set_property_native("pause", false)
        state.paused_by_menu = false
      end
      suppress_native_subs()
      set_osc_suppressed(true, true)
      state.active = true
      update_keybindings()
      show_toast("Track extraction failed (" .. tostring(ext_err or "unsupported") .. "); using live sub-text fallback.", 4.5)
      return
    end

    state.menu_status = string.format(
      from_cache and "Syncing %d cached cues to LinguaRead..." or "Syncing %d cues to LinguaRead...",
      #extracted_cues
    )
    render_all()

    local payload_cues = {}
    local cap = math.min(#extracted_cues, 5000)
    for i = 1, cap do
      local c = extracted_cues[i]
      payload_cues[i] = {
        startSeconds = c.startSeconds,
        endSeconds = c.endSeconds,
        text = c.text,
      }
    end

    net.request("POST", "/api/mpv/session", {
      languageId = snap.language_id,
      title = media_title,
      cues = payload_cues,
    }, { timeout = 90, playback_only = true }, function(api_ok, data, _, api_err)
      if sync_id ~= state.sync_seq then
        return
      end
      state.menu_busy = false
      if not api_ok or type(data) ~= "table" or not data.textId then
        state.menu_status = nil
        state.menu_error = tostring(api_err or "Failed to sync session with LinguaRead.")
        render_all()
        return
      end

      -- Flush previous session if re-syncing
      if state.active then
        flush_listening_and_progress(true)
      end
      reset_active_session_fields()

      state.live_fallback = false
      state.text_id = data.textId
      state.title = data.title or media_title
      state.language_id = data.languageId or snap.language_id
      state.language_code = data.languageCode or ""
      state.study_revision = data.studyRevision or ""
      state.study_track_id = snap.study_track_id
      state.ref_mode = snap.ref_mode or "peek"
      state.auto_translate_override = snap.auto_translate or "auto"
      state.cues = data.cues or {}

      build_word_cache_from_cues(state.cues)
      set_study_sub_delay(snap.sub_delay, false, true)
      set_ref_sub_delay(snap.ref_sub_delay, false, true)
      suppress_native_subs()
      set_osc_suppressed(true, true)

      -- Start periodic listening/progress flush timer
      local interval = math.max(10, tonumber(opts.sync_interval_seconds) or 60)
      state.sync_timer = mp.add_periodic_timer(interval, function()
        flush_listening_and_progress(false)
      end)

      -- Close menu & unpause if menu paused playback
      state.menu_open = false
      state.menu_status = nil
      state.menu_error = nil
      state.menu_confirm_resync = false
      state.menu_hover_row = nil
      state.menu_hover_part = nil
      if state.paused_by_menu then
        mp.set_property_native("pause", false)
        state.paused_by_menu = false
      end
      state.is_playing = not mp.get_property_native("pause")
      state.play_wall_start = state.is_playing and mp.get_time() or nil

      state.active = true
      update_keybindings()
      if not sync_cues_for_pos(nil, false, true) then
        render_all()
      end

      -- Load local reference track (zero network requests)
      if snap.ref_track_id and snap.ref_track_id ~= snap.study_track_id then
        load_reference_track_local(snap.ref_track_id)
      end

      -- Background auto-translate if enabled
      local should_auto = (state.auto_translate_override == "on")
        or (state.auto_translate_override == "auto" and state.server_prefs.autoTranslateOnOpen == true)
      if should_auto then
        trigger_auto_translate(state.text_id, state.auto_translate_override == "on")
      end
    end)
  end)
end

---------------------------------------------------------------------------
-- Ctrl+l Setup Picker Menu
---------------------------------------------------------------------------
local menu = {}

local function build_menu_rows(preserve_selected_id)
  local prev_id = nil
  if preserve_selected_id and state.menu_rows and state.menu_rows[state.menu_cursor] then
    prev_id = state.menu_rows[state.menu_cursor].id
  end

  local d = state.menu_draft
  local rows = {}
  local lang_obj = find_language_by_id(d.language_id)
  local study_track = nil
  local ref_track = nil
  for i = 1, #d.tracks do
    if d.tracks[i].id == d.study_track_id then study_track = d.tracks[i] end
    if d.tracks[i].id == d.ref_track_id then ref_track = d.tracks[i] end
  end

  local ref_mode_label = d.ref_mode == "always" and "Always Visible"
    or (d.ref_mode == "hidden" and "Hidden" or "Peek on Hover/Pause")
  local auto_default = state.server_prefs.autoTranslateOnOpen and "On" or "Off"
  local auto_label = d.auto_translate == "on" and "On"
    or (d.auto_translate == "off" and "Off" or ("Auto (Settings: " .. auto_default .. ")"))

  rows[#rows + 1] = {
    id = "language",
    kind = "cycle",
    label = "Study Language",
    value = lang_obj and (lang_obj.name .. " (" .. lang_obj.code .. ")") or "None",
  }
  rows[#rows + 1] = {
    id = "study_track",
    kind = "cycle",
    label = "Study Sub Track",
    value = study_track and format_track_label(study_track) or "No text tracks found",
  }
  rows[#rows + 1] = {
    id = "ref_track",
    kind = "cycle",
    label = "Reference Sub Track",
    value = ref_track and format_track_label(ref_track) or "None",
  }
  rows[#rows + 1] = {
    id = "ref_mode",
    kind = "cycle",
    label = "Reference Display Mode",
    value = ref_mode_label,
  }
  rows[#rows + 1] = {
    id = "sub_delay",
    kind = "cycle",
    label = "Study Sub Delay (z / Z)",
    value = format_delay(d.sub_delay),
  }
  if d.ref_track_id ~= nil then
    rows[#rows + 1] = {
      id = "ref_sub_delay",
      kind = "cycle",
      label = "Ref Sub Delay (Alt+z / Z)",
      value = format_delay(d.ref_sub_delay),
    }
  end
  rows[#rows + 1] = {
    id = "auto_translate",
    kind = "cycle",
    label = "Auto-Translate Unknown Words",
    value = auto_label,
  }

  if not state.active then
    rows[#rows + 1] = {
      id = "start_sync",
      kind = "action",
      label = "[Start & Sync Episode to Library]",
    }
    rows[#rows + 1] = {
      id = "cancel",
      kind = "action",
      label = "[Cancel]",
    }
  else
    rows[#rows + 1] = {
      id = "apply_display",
      kind = "action",
      label = "[Apply Display Settings] (local only)",
    }
    rows[#rows + 1] = {
      id = "auto_translate_now",
      kind = "action",
      label = "[Run Auto-Translate Now]",
    }
    local study_changed = (d.language_id ~= state.language_id) or (d.study_track_id ~= state.study_track_id)
    if study_changed then
      rows[#rows + 1] = {
        id = "resync",
        kind = "action",
        label = state.menu_confirm_resync
          and "[Confirm Re-Sync Study Track to Library]"
          or "[Re-Sync Study Track to Library]",
      }
    end
    rows[#rows + 1] = {
      id = "stop_session",
      kind = "action",
      label = "[Stop Session]",
    }
    rows[#rows + 1] = {
      id = "cancel",
      kind = "action",
      label = "[Close Menu]",
    }
  end

  state.menu_rows = rows
  if prev_id then
    for i = 1, #rows do
      if rows[i].id == prev_id then
        state.menu_cursor = i
        break
      end
    end
  end
  if state.menu_cursor < 1 then state.menu_cursor = 1 end
  if state.menu_cursor > #rows then state.menu_cursor = #rows end
end

local function pick_default_ref_track(tracks, study_track_id, target_code)
  if type(target_code) ~= "string" or trim(target_code) == "" or not tracks then
    return nil
  end
  local tnorm = trim(target_code):lower():gsub("_", "-")
  local tbase = tnorm:match("^([^%-]+)") or tnorm
  local tmapped = ISO3_TO_ISO2[tbase] or tbase
  for i = 1, #tracks do
    local t = tracks[i]
    if t.id ~= study_track_id and type(t.lang) == "string" and t.lang ~= "" then
      local lnorm = trim(t.lang):lower():gsub("_", "-")
      local lbase = lnorm:match("^([^%-]+)") or lnorm
      local lmapped = ISO3_TO_ISO2[lbase] or lbase
      if lnorm == tnorm or lbase == tbase or lmapped == tmapped then
        return t
      end
    end
  end
  return nil
end

local function cycle_draft_field(row_id, dir)
  if state.menu_busy then return end
  local d = state.menu_draft
  if not d then return end
  state.menu_confirm_resync = false

  if row_id == "language" and #state.languages > 0 then
    local _, idx = find_language_by_id(d.language_id)
    idx = idx or 1
    local next_idx = ((idx - 1 + dir) % #state.languages) + 1
    d.language_id = state.languages[next_idx].languageId
  elseif row_id == "study_track" and #d.tracks > 0 then
    local idx = 1
    for i = 1, #d.tracks do
      if d.tracks[i].id == d.study_track_id then idx = i break end
    end
    local next_idx = ((idx - 1 + dir) % #d.tracks) + 1
    d.study_track_id = d.tracks[next_idx].id
    if d.ref_track_id == d.study_track_id then
      local alt = not d.ref_track_touched
        and pick_default_ref_track(d.tracks, d.study_track_id, state.server_prefs.translationTargetLanguageCode)
        or nil
      d.ref_track_id = alt and alt.id or nil
      d.ref_track_auto = (alt ~= nil)
    end
  elseif row_id == "ref_track" then
    local options_ids = { false }
    for i = 1, #d.tracks do
      if d.tracks[i].id ~= d.study_track_id then
        options_ids[#options_ids + 1] = d.tracks[i].id
      end
    end
    local idx = 1
    for i = 1, #options_ids do
      if (options_ids[i] or nil) == d.ref_track_id then idx = i break end
    end
    local next_idx = ((idx - 1 + dir) % #options_ids) + 1
    d.ref_track_id = options_ids[next_idx] or nil
    d.ref_track_touched = true
    d.ref_track_auto = false
  elseif row_id == "ref_mode" then
    local modes = { "peek", "always", "hidden" }
    local idx = 1
    for i = 1, #modes do
      if modes[i] == d.ref_mode then idx = i break end
    end
    local next_idx = ((idx - 1 + dir) % #modes) + 1
    d.ref_mode = modes[next_idx]
  elseif row_id == "sub_delay" then
    d.sub_delay = normalize_delay((d.sub_delay or 0) + dir * get_sub_delay_step())
  elseif row_id == "ref_sub_delay" then
    d.ref_sub_delay = normalize_delay((d.ref_sub_delay or 0) + dir * get_sub_delay_step())
    d.ref_track_touched = true
    d.ref_track_auto = false
  elseif row_id == "auto_translate" then
    local vals = { "auto", "on", "off" }
    local idx = 1
    for i = 1, #vals do
      if vals[i] == d.auto_translate then idx = i break end
    end
    local next_idx = ((idx - 1 + dir) % #vals) + 1
    d.auto_translate = vals[next_idx]
  end
  build_menu_rows()
  render_all()
end

function menu.close()
  if not state.menu_open then return end
  state.sync_seq = state.sync_seq + 1
  state.menu_busy = false
  state.menu_open = false
  state.menu_error = nil
  state.menu_status = nil
  state.menu_confirm_resync = false
  state.menu_hover_row = nil
  state.menu_hover_part = nil
  if state.paused_by_menu then
    mp.set_property_native("pause", false)
    state.paused_by_menu = false
  end
  if not state.active then
    set_osc_suppressed(false)
  end
  update_keybindings()
  render_all()
end

local function activate_menu_row(idx)
  if state.menu_busy then return end
  local row = state.menu_rows[idx]
  if not row then return end

  if row.kind == "cycle" then
    cycle_draft_field(row.id, 1)
    return
  end

  if row.id == "cancel" then
    menu.close()
  elseif row.id == "start_sync" then
    start_or_resync_session(state.menu_draft)
  elseif row.id == "apply_display" then
    local d = state.menu_draft
    local ref_track_changed = (d.ref_track_id ~= state.ref_track_id)
    local next_ref_track_id = d.ref_track_id
    state.ref_mode = d.ref_mode
    state.auto_translate_override = d.auto_translate
    menu.close()
    set_study_sub_delay(d.sub_delay, false, true)
    set_ref_sub_delay(d.ref_sub_delay, false, true)
    show_toast("Display settings updated locally.", 2.0)
    if ref_track_changed then
      load_reference_track_local(next_ref_track_id)
    end
  elseif row.id == "auto_translate_now" then
    if state.text_id then
      local tid = state.text_id
      menu.close()
      trigger_auto_translate(tid, true)
    end
  elseif row.id == "resync" then
    if not state.menu_confirm_resync then
      state.menu_confirm_resync = true
      build_menu_rows()
      render_all()
    else
      start_or_resync_session(state.menu_draft)
    end
  elseif row.id == "stop_session" then
    state.menu_open = false
    state.menu_hover_row = nil
    state.menu_hover_part = nil
    state.paused_by_menu = false
    stop_session("LinguaRead session stopped.")
  end
end

local function init_menu_draft()
  local tracks = get_text_sub_tracks()
  local active_sid = mp.get_property_native("sid")
  local active_sec = mp.get_property_native("secondary-sid")

  local study_track = nil
  local ref_track = nil
  local ref_track_auto = false

  if state.active then
    for i = 1, #tracks do
      if tracks[i].id == state.study_track_id then study_track = tracks[i] end
      if tracks[i].id == state.ref_track_id then ref_track = tracks[i] end
    end
  end

  if not study_track then
    for i = 1, #tracks do
      if tracks[i].id == active_sid then study_track = tracks[i] break end
    end
  end
  if not study_track and #tracks > 0 then
    study_track = tracks[1]
  end

  if not state.active and not ref_track and active_sec then
    for i = 1, #tracks do
      if tracks[i].id == active_sec and (not study_track or tracks[i].id ~= study_track.id) then
        ref_track = tracks[i]
        break
      end
    end
  end
  if not state.active and not ref_track then
    ref_track = pick_default_ref_track(tracks, study_track and study_track.id, state.server_prefs.translationTargetLanguageCode)
    ref_track_auto = (ref_track ~= nil)
  end
  if study_track and ref_track and ref_track.id == study_track.id then
    ref_track = nil
    ref_track_auto = false
  end

  local lang_id = state.active and state.language_id
    or map_track_lang_to_lingua_id(study_track and study_track.lang, state.languages, state.server_prefs.defaultLanguageId)

  local cur_sub_delay = mp.get_property_number("sub-delay")
  if type(cur_sub_delay) == "number" then
    state.sub_delay = normalize_delay(cur_sub_delay)
  end
  local cur_sec_delay = mp.get_property_number("secondary-sub-delay")
  if type(cur_sec_delay) == "number" then
    state.secondary_sub_delay_supported = true
    state.ref_sub_delay = normalize_delay(cur_sec_delay)
  end

  state.menu_draft = {
    tracks = tracks,
    language_id = lang_id,
    study_track_id = study_track and study_track.id or nil,
    ref_track_id = ref_track and ref_track.id or nil,
    ref_track_touched = false,
    ref_track_auto = ref_track_auto,
    ref_mode = state.ref_mode,
    sub_delay = state.sub_delay or 0,
    ref_sub_delay = state.ref_sub_delay or 0,
    auto_translate = state.auto_translate_override,
  }
  state.menu_confirm_resync = false
  build_menu_rows()
  local default_row_id = state.active and "apply_display" or (#tracks > 0 and "start_sync" or nil)
  state.menu_cursor = 1
  if default_row_id then
    for i = 1, #state.menu_rows do
      if state.menu_rows[i].id == default_row_id then
        state.menu_cursor = i
        break
      end
    end
  end
end

function menu.open()
  if state.menu_open then
    menu.close()
    return
  end

  cancel_text_input()
  if state.popup then
    state.popup = nil
    state.popup_rect = nil
  end
  state.drag = nil

  if not mp.get_property_native("pause") then
    mp.set_property_native("pause", true)
    state.paused_by_menu = true
  else
    state.paused_by_menu = false
  end

  state.menu_open = true
  state.menu_error = nil
  state.menu_status = nil
  state.menu_confirm_resync = false
  state.hover_cue_idx = nil
  state.hover_tok_idx = nil
  state.hover_in_sub_zone = false
  state.hover_button_idx = nil
  state.menu_hover_row = nil
  state.menu_hover_part = nil
  set_osc_suppressed(true, true)
  init_menu_draft()
  update_keybindings()
  render_all()

  if not state.languages_loading then
    state.languages_loading = true
    net.request("GET", "/api/mpv/languages", nil, { timeout = 15, playback_only = true }, function(ok, data, _, err)
      state.languages_loading = false
      if not ok or type(data) ~= "table" then
        state.menu_error = "Could not reach LinguaRead server: " .. tostring(err)
        render_all()
        return
      end
      state.languages = data.languages or {}
      state.languages_loaded = true
      state.server_prefs = {
        translationTargetLanguageCode = data.translationTargetLanguageCode or "EN",
        pauseOnWordClick = data.pauseOnWordClick == true,
        autoTranslateWords = data.autoTranslateWords ~= false,
        autoTranslateOnOpen = data.autoTranslateOnOpen == true,
        autoTranslateWordStatus = tonumber(data.autoTranslateWordStatus) or 5,
        wordTranslationProvider = data.wordTranslationProvider or "deepl",
        defaultLanguageId = tonumber(data.defaultLanguageId) or 0,
      }
      if state.menu_open and state.menu_draft then
        if not state.active then
          local st = nil
          for i = 1, #state.menu_draft.tracks do
            if state.menu_draft.tracks[i].id == state.menu_draft.study_track_id then
              st = state.menu_draft.tracks[i]
              break
            end
          end
          state.menu_draft.language_id = map_track_lang_to_lingua_id(
            st and st.lang, state.languages, state.server_prefs.defaultLanguageId
          )
          if not state.menu_draft.ref_track_touched
             and (state.menu_draft.ref_track_auto or not state.menu_draft.ref_track_id) then
            local default_ref = pick_default_ref_track(
              state.menu_draft.tracks,
              state.menu_draft.study_track_id,
              state.server_prefs.translationTargetLanguageCode
            )
            state.menu_draft.ref_track_id = default_ref and default_ref.id or nil
            state.menu_draft.ref_track_auto = (default_ref ~= nil)
          end
        end
        build_menu_rows(true)
        render_all()
      end
    end)
  end
end

function menu.toggle()
  if state.menu_open then
    menu.close()
  else
    menu.open()
  end
end

---------------------------------------------------------------------------
-- OSD Layout & Rendering (ASS events, dynamic aspect ratio, exact hit rects)
---------------------------------------------------------------------------
local function wrap_cue_tokens(tokens, font_size, max_width)
  local rows = {}
  local cur_row = {}
  local cur_w = 0

  local function push_row()
    -- Trim trailing whitespace-only tokens on wrapped rows
    while #cur_row > 0 and not cur_row[#cur_row].isWord and trim(cur_row[#cur_row].text) == "" do
      local popped = table.remove(cur_row)
      cur_w = cur_w - popped.width
    end
    rows[#rows + 1] = { items = cur_row, width = math.max(0, cur_w) }
    cur_row = {}
    cur_w = 0
  end

  for idx = 1, #tokens do
    local tok = resolve_cue_token_state(tokens[idx])
    local raw = tok.text or ""
    if raw:find("\n", 1, true) then
      local pos = 1
      local raw_len = #raw
      while pos <= raw_len do
        local nl = raw:find("\n", pos, true)
        if not nl then
          local part = raw:sub(pos)
          if part ~= "" then
            local pw = utf8x.measure_px(part, font_size)
            if #cur_row > 0 and (cur_w + pw) > max_width then
              push_row()
            end
            cur_row[#cur_row + 1] = {
              tok_idx = idx,
              text = part,
              isWord = tok.isWord,
              status = tok.status or 0,
              term = tok.term or "",
              width = pw,
            }
            cur_w = cur_w + pw
          end
          break
        end
        if nl > pos then
          local part = raw:sub(pos, nl - 1)
          local pw = utf8x.measure_px(part, font_size)
          if #cur_row > 0 and (cur_w + pw) > max_width then
            push_row()
          end
          cur_row[#cur_row + 1] = {
            tok_idx = idx,
            text = part,
            isWord = tok.isWord,
            status = tok.status or 0,
            term = tok.term or "",
            width = pw,
          }
          cur_w = cur_w + pw
        end
        push_row()
        pos = nl + 1
      end
    else
      local w = utf8x.measure_px(raw, font_size)
      if #cur_row == 0 and not tok.isWord and trim(raw) == "" then
        -- Skip leading space at start of wrapped line
      else
        if #cur_row > 0 and tok.isWord and (cur_w + w) > max_width then
          push_row()
        end
        cur_row[#cur_row + 1] = {
          tok_idx = idx,
          text = raw,
          isWord = tok.isWord,
          status = tok.status or 0,
          term = tok.term or "",
          width = w,
        }
        cur_w = cur_w + w
      end
    end
  end

  if #cur_row > 0 or #rows == 0 then
    push_row()
  end
  return rows
end

local function wrap_plain_text(text, font_size, max_width)
  local lines = {}
  for para in (tostring(text or "") .. "\n"):gmatch("([^\n]*)\n") do
    local cur = ""
    local cur_w = 0
    for word in para:gmatch("%S+") do
      local space_w = cur ~= "" and utf8x.measure_px(" ", font_size) or 0
      local ww = utf8x.measure_px(word, font_size)
      if cur ~= "" and (cur_w + space_w + ww) > max_width then
        lines[#lines + 1] = { text = cur, width = cur_w }
        cur = word
        cur_w = ww
      else
        cur = cur ~= "" and (cur .. " " .. word) or word
        cur_w = cur_w + space_w + ww
      end
    end
    if cur ~= "" or #lines == 0 then
      lines[#lines + 1] = { text = cur, width = cur_w }
    end
  end
  return lines
end

local function clamp_wrapped_lines(lines, max_lines, font_size, max_width)
  if #lines <= max_lines then return lines end
  local last = lines[max_lines]
  local raw = trim((last and last.text) or ""):gsub("…$", "")
  if raw == "" then
    last.text = "…"
  else
    local with_ell = raw .. "…"
    if utf8x.measure_px(with_ell, font_size) <= max_width then
      last.text = with_ell
    else
      local limit = math.max(2, utf8x.len(raw))
      local truncated = utf8x.truncate(raw .. " ", limit)
      while limit > 2 and utf8x.measure_px(truncated, font_size) > max_width do
        limit = limit - 1
        truncated = utf8x.truncate(raw .. " ", limit)
      end
      last.text = truncated
    end
  end
  for i = max_lines + 1, #lines do
    lines[i] = nil
  end
  return lines
end

local function ass_rect(x0, y0, x1, y1, color_bgr, alpha_hex)
  local w = math.max(1, math.floor(x1 - x0 + 0.5))
  local h = math.max(1, math.floor(y1 - y0 + 0.5))
  return string.format(
    "{\\an7\\pos(%.1f,%.1f)\\p1\\bord0\\shad0\\1c&H%s&\\1a&H%s&}m 0 0 l %d 0 %d %d 0 %d{\\p0}",
    x0, y0, color_bgr, alpha_hex or "22", w, w, h, h
  )
end

local function ass_rounded_rect(x0, y0, x1, y1, radius, color_bgr, alpha_hex, border_bgr, border_alpha)
  local w = math.max(2, math.floor(x1 - x0 + 0.5))
  local h = math.max(2, math.floor(y1 - y0 + 0.5))
  local r = math.max(0, math.min(math.floor(radius or 10), math.floor(w / 2), math.floor(h / 2)))
  if r < 2 then
    return ass_rect(x0, y0, x1, y1, color_bgr, alpha_hex)
  end
  local k = math.floor(r * 0.5523 + 0.5)
  local c = r - k
  local border_tag = border_bgr
    and string.format("\\bord1\\3c&H%s&\\3a&H%s&", border_bgr, border_alpha or "40")
    or "\\bord0"
  return string.format(
    "{\\an7\\pos(%.1f,%.1f)\\p1%s\\shad0\\1c&H%s&\\1a&H%s&}m %d 0 l %d 0 b %d 0 %d %d %d %d l %d %d b %d %d %d %d %d %d l %d %d b %d %d 0 %d 0 %d l 0 %d b 0 %d %d 0 %d 0{\\p0}",
    x0, y0, border_tag, color_bgr, alpha_hex or "22",
    r, w - r,
    w - c, w, c, w, r,
    w, h - r,
    w, h - c, w - c, h, w - r, h,
    r, h,
    c, h, h - c, h - r,
    r,
    c, c, r
  )
end

local function render_main_subtitles()
  state.token_rects = {}
  state.sub_zone_rect = nil

  local events = {}
  if state.toast_text and state.toast_text ~= "" then
    local toast_fs = 24
    local toast_str = utf8x.truncate(state.toast_text, 76)
    local toast_w = math.min(state.res_x - 80, math.max(180, math.floor(utf8x.measure_px(toast_str, toast_fs) + 44)))
    local toast_h = 40
    local tx0 = (state.res_x - toast_w) / 2
    local ty0 = 20
    events[#events + 1] = ass_rounded_rect(tx0, ty0, tx0 + toast_w, ty0 + toast_h, 10, "14121A", "1C", "3C3848", "50")
    events[#events + 1] = string.format(
      "{\\an5\\pos(%.1f,%.1f)\\q2\\fn%s\\fs%d\\bord0\\shad0\\1c&HFFFFFF&}%s",
      state.res_x / 2, ty0 + toast_h / 2, opts.font_name, toast_fs, ass_escape(toast_str)
    )
  end

  if not state.active then
    overlay_main.data = table.concat(events, "\n")
    overlay_main:update()
    return
  end

  local font_size = tonumber(opts.font_size) or 44
  local ref_font_size = tonumber(opts.ref_font_size) or 32
  local margin_bottom = tonumber(opts.margin_bottom) or 34
  local max_width = state.res_x * (tonumber(opts.max_line_width_ratio) or 0.84)

  local pos = mp.get_property_native("time-pos")
  if type(pos) ~= "number" then
    pos = state.last_known_pos
  end
  local active_ref_lines = {}
  local show_ref = (state.ref_mode == "always")
    or (state.ref_mode == "peek" and (state.hover_in_sub_zone or state.popup ~= nil or state.drag ~= nil or mp.get_property_native("pause")))
  if show_ref and #state.ref_cues > 0 and type(pos) == "number" then
    local ref_indices = find_cues_at_time(state.ref_cues, pos - (state.ref_sub_delay or 0))
    if #ref_indices > 0 then
      local combined_ref = {}
      for i = 1, #ref_indices do
        combined_ref[#combined_ref + 1] = state.ref_cues[ref_indices[i]].text
      end
      active_ref_lines = wrap_plain_text(table.concat(combined_ref, "\n"), ref_font_size, max_width)
    end
  end

  local ref_line_h = math.floor(ref_font_size * 1.22 + 0.5)

  local primary_rows = {}
  local cue_idx = state.current_cue_idx
  local cue = cue_idx and state.cues[cue_idx] or nil

  if cue and cue.tokens and #cue.tokens > 0 then
    primary_rows = wrap_cue_tokens(cue.tokens, font_size, max_width)
  elseif state.live_fallback and state.live_sub_text ~= "" then
    -- Lightweight live tokenization so words remain clickable in live fallback mode
    local live_tokens = {}
    local idx = 1
    local s = state.live_sub_text
    local n = #s
    while idx <= n do
      local ws_s, ws_e = s:find("^[%s%p]+", idx)
      if ws_s then
        live_tokens[#live_tokens + 1] = { text = s:sub(ws_s, ws_e), term = "", isWord = false, status = 0 }
        idx = ws_e + 1
      else
        local w_s, w_e = s:find("^[^%s%p]+", idx)
        if not w_s then break end
        local w = s:sub(w_s, w_e)
        live_tokens[#live_tokens + 1] = { text = w, term = utf8x.lower(w), isWord = true, status = 0 }
        idx = w_e + 1
      end
    end
    state.cues[1] = {
      startSeconds = mp.get_property_native("sub-start") or 0,
      endSeconds = mp.get_property_native("sub-end") or 0,
      text = state.live_sub_text,
      tokens = live_tokens,
    }
    cue_idx = 1
    primary_rows = wrap_cue_tokens(live_tokens, font_size, max_width)
  end

  local pri_line_h = math.floor(font_size * 1.20 + 0.5)
  local pri_ink_h = #primary_rows > 0 and ((#primary_rows - 1) * pri_line_h + font_size) or 0
  local ref_gap = (#primary_rows > 0 and #active_ref_lines > 0) and 8 or 0
  local ref_ink_h = #active_ref_lines > 0 and ((#active_ref_lines - 1) * ref_line_h + ref_font_size) or 0
  local peek_reserve_h = (state.ref_mode == "peek" and #state.ref_cues > 0 and #primary_rows > 0)
    and (ref_font_size + 8)
    or 0
  local total_ink_h = pri_ink_h + ref_gap + ref_ink_h
  local layout_h = math.max(total_ink_h, pri_ink_h + peek_reserve_h)
  local base_y = state.res_y - margin_bottom - layout_h

  if #primary_rows > 0 or #active_ref_lines > 0 then
    local max_w = 0
    for i = 1, #primary_rows do
      if primary_rows[i].width > max_w then max_w = primary_rows[i].width end
    end
    for i = 1, #active_ref_lines do
      if active_ref_lines[i].width > max_w then max_w = active_ref_lines[i].width end
    end
    local pad_x = 22
    local pad_y = 12
    local box_w = math.min(state.res_x - 32, max_w + pad_x * 2)
    local box_x0 = (state.res_x - box_w) / 2
    local box_y0 = base_y - pad_y
    local visual_y1 = base_y + total_ink_h + pad_y
    local zone_y1 = base_y + layout_h + pad_y
    state.sub_zone_rect = { x0 = box_x0, y0 = box_y0, x1 = box_x0 + box_w, y1 = zone_y1 }
    local box_mode = trim(tostring(opts.subtitle_box or "none")):lower()
    local show_box = (box_mode == "always")
      or (box_mode == "hover" and (state.hover_in_sub_zone or state.popup ~= nil or state.drag ~= nil or #active_ref_lines > 0))
    if show_box then
      events[#events + 1] = ass_rounded_rect(box_x0, box_y0, box_x0 + box_w, visual_y1, 12, "100E14", "34", "3A3848", "68")
    end
  end

  local sel_lo, sel_hi = nil, nil
  if state.drag and state.drag.cue_idx == cue_idx then
    sel_lo = math.min(state.drag.anchor_idx, state.drag.current_idx)
    sel_hi = math.max(state.drag.anchor_idx, state.drag.current_idx)
  elseif state.popup and state.popup.cue_idx == cue_idx then
    sel_lo = math.min(state.popup.start_idx, state.popup.end_idx)
    sel_hi = math.max(state.popup.start_idx, state.popup.end_idx)
  end
  local is_multi = (sel_lo ~= nil and (state.drag ~= nil or sel_lo < sel_hi))

  local cur_y = base_y
  for r = 1, #primary_rows do
    local row = primary_rows[r]
    if is_multi then
      local span_x0, span_x1 = nil, nil
      local scan_x = (state.res_x - row.width) / 2
      for k = 1, #row.items do
        local item = row.items[k]
        local in_sel = (item.tok_idx >= sel_lo and item.tok_idx <= sel_hi)
        if in_sel then
          if not span_x0 then span_x0 = scan_x end
          span_x1 = scan_x + item.width
        elseif span_x0 then
          if span_x1 > span_x0 then
            events[#events + 1] = ass_rounded_rect(span_x0 - 4, cur_y + 2, span_x1 + 4, cur_y + pri_line_h - 4, 6, "443414", "68", "33EEFF", "88")
          end
          span_x0, span_x1 = nil, nil
        end
        scan_x = scan_x + item.width
      end
      if span_x0 and span_x1 > span_x0 then
        events[#events + 1] = ass_rounded_rect(span_x0 - 4, cur_y + 2, span_x1 + 4, cur_y + pri_line_h - 4, 6, "443414", "68", "33EEFF", "88")
      end
    end

    local cur_x = (state.res_x - row.width) / 2
    local line_parts = {
      string.format(
        "{\\an8\\pos(%.1f,%.1f)\\q2\\fn%s\\fs%d\\bord2.8\\shad1.6\\3c&H0A0A0E&\\4c&H000000&\\4a&H45&}",
        state.res_x / 2, cur_y, opts.font_name, font_size
      )
    }
    local cur_color, cur_u = nil, nil

    for k = 1, #row.items do
      local item = row.items[k]
      local is_hovered = (not state.drag and state.hover_cue_idx == cue_idx and state.hover_tok_idx == item.tok_idx and item.isWord)
      local is_selected = (sel_lo ~= nil and item.tok_idx >= sel_lo and item.tok_idx <= sel_hi)
      local color
      local u = 0
      if is_selected or is_hovered then
        color = "33EEFF"
        u = 1
      elseif item.isWord then
        color = STATUS_COLORS_BGR[item.status] or "FFFFFF"
      else
        color = "EBEBF2"
      end

      if item.isWord and cue_idx then
        state.token_rects[#state.token_rects + 1] = {
          cue_idx = cue_idx,
          tok_idx = item.tok_idx,
          x0 = cur_x - 3,
          y0 = cur_y - 2,
          x1 = cur_x + item.width + 3,
          y1 = cur_y + pri_line_h,
        }
      end

      if color ~= cur_color or u ~= cur_u then
        line_parts[#line_parts + 1] = string.format("{\\1c&H%s&\\u%d}", color, u)
        cur_color = color
        cur_u = u
      end
      line_parts[#line_parts + 1] = ass_escape(item.text)
      cur_x = cur_x + item.width
    end

    events[#events + 1] = table.concat(line_parts)
    cur_y = cur_y + pri_line_h
  end

  if #active_ref_lines > 0 then
    cur_y = base_y + pri_ink_h + ref_gap
    for r = 1, #active_ref_lines do
      events[#events + 1] = string.format(
        "{\\an8\\pos(%.1f,%.1f)\\q2\\fn%s\\fs%d\\bord2.2\\shad1.3\\1c&HD8DEE4&\\3c&H0A0A0E&\\4c&H000000&\\4a&H45&}%s",
        state.res_x / 2, cur_y, opts.font_name, ref_font_size, ass_escape(active_ref_lines[r].text)
      )
      cur_y = cur_y + ref_line_h
    end
  end

  overlay_main.data = table.concat(events, "\n")
  overlay_main:update()
end

local function render_popup()
  local p = state.popup
  if not p then
    state.popup_rect = nil
    if opts.hover_tooltip and state.active and not state.menu_open and not state.drag and state.hover_cue_idx and state.hover_tok_idx then
      local cue = state.cues[state.hover_cue_idx]
      local tok = cue and cue.tokens and cue.tokens[state.hover_tok_idx]
      local resolved = tok and resolve_cue_token_state(tok) or nil
      if resolved and resolved.isWord and type(resolved.translation) == "string" and trim(resolved.translation) ~= "" then
        local tr = nil
        for i = 1, #state.token_rects do
          local r = state.token_rects[i]
          if r.cue_idx == state.hover_cue_idx and r.tok_idx == state.hover_tok_idx then
            tr = r
            break
          end
        end
        local t_word = utf8x.truncate(resolved.term ~= "" and resolved.term or resolved.text, 32)
        local t_trans = utf8x.truncate(trim(resolved.translation):gsub("\r?\n", " "), 72)
        local tip_fs = 22
        local tip_text = t_word .. "  ·  " .. t_trans
        local pill_w = math.min(state.res_x - 48, math.max(120, math.floor(utf8x.measure_px(tip_text, tip_fs) + 32)))
        local pill_h = 36
        local center_x = tr and ((tr.x0 + tr.x1) / 2) or (state.res_x / 2)
        local px0 = math.max(24, math.min(state.res_x - pill_w - 24, math.floor(center_x - pill_w / 2)))
        local anchor_y = (state.sub_zone_rect and state.sub_zone_rect.y0) or (tr and tr.y0) or (state.res_y - 120)
        local py0 = math.max(20, math.floor(anchor_y - pill_h - 12))
        local st_color = STATUS_COLORS_BGR[resolved.status or 0] or "FFFFFF"
        local tip_events = {
          ass_rounded_rect(px0, py0, px0 + pill_w, py0 + pill_h, 9, "14121A", "18", "3E3A4C", "50"),
          string.format(
            "{\\an5\\pos(%.1f,%.1f)\\q2\\fn%s\\fs%d\\b1\\bord0\\shad0\\1c&H%s&}%s{\\b0\\1c&H9090A0&}  ·  {\\1c&HF4F4F8&}%s",
            px0 + pill_w / 2, py0 + pill_h / 2, opts.font_name, tip_fs, st_color, ass_escape(t_word), ass_escape(t_trans)
          ),
        }
        overlay_popup.data = table.concat(tip_events, "\n")
        overlay_popup:update()
        return
      end
    end
    overlay_popup.data = ""
    overlay_popup:update()
    return
  end

  p.buttons = {}
  local box_w = math.min(680, state.res_x - 80)
  local inner_w = box_w - 44
  local trans_fs = 26
  local header_fs = 29
  local btn_fs = 21

  local trans_str = p.loading and "Translating..."
    or (p.error and ("Error: " .. p.error))
    or (p.appending and (((p.translation and p.translation ~= "") and (p.translation .. "  + AI…")) or "+ AI…"))
    or ((p.translation and p.translation ~= "") and p.translation)
    or "(No translation — e: AI context, E: + AI, w: edit, 1-5: save)"

  local trans_lines = wrap_plain_text(trans_str, trans_fs, inner_w)
  local sent_lines = {}
  if p.sentence_translation and p.sentence_translation ~= "" then
    sent_lines = clamp_wrapped_lines(wrap_plain_text("Sentence: " .. p.sentence_translation, 22, inner_w), 4, 22, inner_w)
  elseif p.loading_sentence then
    sent_lines = wrap_plain_text("Sentence: Translating...", 22, inner_w)
  end

  local btn_defs = {
    { label = "1", action = "grade", val = 1 },
    { label = "2", action = "grade", val = 2 },
    { label = "3", action = "grade", val = 3 },
    { label = "4", action = "grade", val = 4 },
    { label = "5", action = "grade", val = 5 },
    { label = "Ignore (i)", action = "grade", val = 6 },
    { label = "Sentence (t)", action = "sent" },
    { label = "AI Context (e)", action = "ai" },
    { label = "+ AI (E)", action = "ai_add" },
    { label = "Edit (w)", action = "edit" },
    { label = "Replay (r)", action = "replay" },
  }

  local header_h = 44
  local sent_h = #sent_lines > 0 and (#sent_lines * 28 + 10) or 0
  local btn_rows = { {} }
  local cur_bw = 0
  for i = 1, #btn_defs do
    local b = btn_defs[i]
    local bw = math.max(36, math.floor(utf8x.measure_px(b.label, btn_fs) + 22))
    local row = btn_rows[#btn_rows]
    if #row > 0 and (cur_bw + 8 + bw) > inner_w then
      row = {}
      btn_rows[#btn_rows + 1] = row
      cur_bw = 0
    end
    row[#row + 1] = { def = b, width = bw }
    cur_bw = cur_bw + (#row > 1 and 8 or 0) + bw
  end
  local btn_row_h = 40
  local btns_total_h = #btn_rows * btn_row_h
  local hint_h = 24
  local pad = 22
  local anchor_top = state.sub_zone_rect and (state.sub_zone_rect.y0 - 18) or (state.res_y - 240)
  local fixed_h = pad * 2 + header_h + sent_h + btns_total_h + hint_h + 14
  local max_trans_lines = math.max(2, math.min(6, math.floor((anchor_top - 24 - fixed_h) / 32)))
  clamp_wrapped_lines(trans_lines, max_trans_lines, trans_fs, inner_w)
  local trans_h = math.max(1, #trans_lines) * 32
  local box_h = fixed_h + trans_h

  local anchor_cx = state.res_x / 2
  local min_tx, max_tx = nil, nil
  for i = 1, #state.token_rects do
    local tr = state.token_rects[i]
    if tr.cue_idx == p.cue_idx and tr.tok_idx >= p.start_idx and tr.tok_idx <= p.end_idx then
      if not min_tx or tr.x0 < min_tx then min_tx = tr.x0 end
      if not max_tx or tr.x1 > max_tx then max_tx = tr.x1 end
    end
  end
  if min_tx and max_tx then
    anchor_cx = (min_tx + max_tx) / 2
  end
  local box_x0 = math.max(28, math.min(state.res_x - box_w - 28, math.floor(anchor_cx - box_w / 2)))
  local box_y0 = math.max(24, math.floor(anchor_top - box_h))

  local st_color = STATUS_COLORS_BGR[p.status or 0] or "FFFFFF"
  local events = {}
  events[#events + 1] = ass_rounded_rect(box_x0, box_y0, box_x0 + box_w, box_y0 + box_h, 14, "16141A", "10", "3E3A4C", "48")
  events[#events + 1] = ass_rounded_rect(box_x0 + 18, box_y0 + 1, box_x0 + box_w - 18, box_y0 + 5, 2, st_color, "00")

  local status_names = {
    [0] = "New", [1] = "Lv1", [2] = "Lv2", [3] = "Lv3", [4] = "Lv4", [5] = "Known", [6] = "Ignored"
  }
  local cy = box_y0 + pad
  local cx = box_x0 + pad
  local close_x0 = box_x0 + box_w - pad - 34
  local close_y0 = cy - 2
  local close_idx = #p.buttons + 1
  local hover_close = (state.hover_button_idx == close_idx)
  p.buttons[close_idx] = { x0 = close_x0, y0 = close_y0, x1 = close_x0 + 34, y1 = close_y0 + 30, action = "close" }
  events[#events + 1] = ass_rounded_rect(close_x0, close_y0, close_x0 + 34, close_y0 + 30, 7,
    hover_close and "3E3848" or "26232D", "14", hover_close and "686078" or "3A3646", "60")
  events[#events + 1] = string.format(
    "{\\an5\\pos(%.1f,%.1f)\\q2\\fn%s\\fs22\\b1\\bord0\\shad0\\1c&H%s&}×",
    close_x0 + 17, close_y0 + 15, opts.font_name, hover_close and "FFFFFF" or "B8B8C6"
  )

  local badge_label = status_names[p.status or 0] or "?"
  local badge_w = math.floor(utf8x.measure_px(badge_label, 18) + 18)
  local max_term_w = math.max(80, close_x0 - cx - badge_w - 24)
  local raw_term = p.term or ""
  local max_term_cps = math.min(46, utf8x.len(raw_term))
  local term_txt = utf8x.truncate(raw_term, max_term_cps)
  while max_term_cps > 8 and (utf8x.measure_px(term_txt, header_fs) * 1.12) > max_term_w do
    max_term_cps = max_term_cps - 2
    term_txt = utf8x.truncate(raw_term, max_term_cps)
  end
  events[#events + 1] = string.format(
    "{\\an7\\pos(%d,%d)\\q2\\fn%s\\fs%d\\b1\\bord0\\shad0\\1c&H%s&}%s",
    cx, cy, opts.font_name, header_fs, st_color, ass_escape(term_txt)
  )

  local badge_x = cx + math.floor(utf8x.measure_px(term_txt, header_fs) * 1.12 + 14)
  if badge_x + badge_w + 10 <= close_x0 then
    local badge_y = cy + 3
    events[#events + 1] = ass_rounded_rect(badge_x, badge_y, badge_x + badge_w, badge_y + 26, 7, "282530", "18", st_color, "48")
    events[#events + 1] = string.format(
      "{\\an5\\pos(%.1f,%.1f)\\q2\\fn%s\\fs17\\b1\\bord0\\shad0\\1c&H%s&}%s",
      badge_x + badge_w / 2, badge_y + 13, opts.font_name, st_color, ass_escape(badge_label)
    )
    if p.provider and p.provider ~= "" then
      local prov_x = badge_x + badge_w + 10
      local prov_txt = "·  " .. p.provider
      if prov_x + utf8x.measure_px(prov_txt, 18) + 8 <= close_x0 then
        events[#events + 1] = string.format(
          "{\\an7\\pos(%d,%d)\\q2\\fn%s\\fs18\\bord0\\shad0\\1c&H9A9AA8&}%s",
          prov_x, cy + 7, opts.font_name, ass_escape(prov_txt)
        )
      end
    end
  end

  cy = cy + header_h
  local trans_color = p.error and "6666FF" or "F4F4F6"
  for i = 1, #trans_lines do
    events[#events + 1] = string.format(
      "{\\an7\\pos(%d,%d)\\q2\\fn%s\\fs%d\\bord0\\shad0\\1c&H%s&}%s",
      cx, cy, opts.font_name, trans_fs, trans_color, ass_escape(trans_lines[i].text)
    )
    cy = cy + 32
  end

  if #sent_lines > 0 then
    cy = cy + 6
    for i = 1, #sent_lines do
      events[#events + 1] = string.format(
        "{\\an7\\pos(%d,%d)\\q2\\fn%s\\fs22\\bord0\\shad0\\1c&HA8E0C0&}%s",
        cx, cy, opts.font_name, ass_escape(sent_lines[i].text)
      )
      cy = cy + 28
    end
  end

  local grade_active_bg = {
    [1] = "303266", [2] = "2A4666", [3] = "2A5860", [4] = "305838", [5] = "385C3A", [6] = "3E3E48",
  }
  cy = cy + 10
  for r = 1, #btn_rows do
    local row = btn_rows[r]
    local bx = cx
    for i = 1, #row do
      local entry = row[i]
      local b = entry.def
      local bw = entry.width
      local bh = 34
      local active_grade = (b.action == "grade" and b.val == p.status)
      local btn_idx = #p.buttons + 1
      local is_hover_btn = (state.hover_button_idx == btn_idx)
      if active_grade then
        events[#events + 1] = ass_rounded_rect(bx, cy, bx + bw, cy + bh, 7,
          grade_active_bg[b.val] or "385C3A", "0C", STATUS_COLORS_BGR[b.val], "30")
      else
        events[#events + 1] = ass_rounded_rect(bx, cy, bx + bw, cy + bh, 7,
          is_hover_btn and "3E3946" or "26232C", "14", is_hover_btn and "686078" or "3A3646", "60")
      end
      events[#events + 1] = string.format(
        "{\\an5\\pos(%.1f,%.1f)\\q2\\fn%s\\fs%d\\bord0\\shad0\\1c&HFFFFFF&}%s",
        bx + bw / 2, cy + bh / 2, opts.font_name, btn_fs, ass_escape(b.label)
      )
      p.buttons[btn_idx] = { x0 = bx, y0 = cy, x1 = bx + bw, y1 = cy + bh, action = b.action, val = b.val }
      bx = bx + bw + 8
    end
    cy = cy + btn_row_h
  end

  cy = cy + 4
  events[#events + 1] = string.format(
    "{\\an7\\pos(%d,%d)\\q2\\fn%s\\fs18\\bord0\\shad0\\1c&H9A9AA6&}Phrase: Drag, Shift+Click, or [ / ]   |   Wheel: level   |   Esc: close",
    cx, cy, opts.font_name
  )

  state.popup_rect = { x0 = box_x0, y0 = box_y0, x1 = box_x0 + box_w, y1 = box_y0 + box_h }
  overlay_popup.data = table.concat(events, "\n")
  overlay_popup:update()
end

local function render_menu()
  if not state.menu_open then
    state.menu_rect = nil
    state.menu_hover_row = nil
    state.menu_hover_part = nil
    overlay_menu.data = ""
    overlay_menu:update()
    return
  end

  build_menu_rows()
  local rows = state.menu_rows
  local box_w = math.max(200, math.min(860, state.res_x - 80))
  local row_h = 46
  local pad = 28
  local header_h = state.active and 92 or 66
  local status_h = (state.menu_error or state.menu_status) and 40 or 0
  local footer_h = 34
  local box_h = pad * 2 + header_h + (#rows * row_h) + status_h + footer_h

  local box_x0 = math.floor((state.res_x - box_w) / 2)
  local box_y0 = math.max(30, math.floor((state.res_y - box_h) / 2))
  state.menu_rect = { x0 = box_x0, y0 = box_y0, x1 = box_x0 + box_w, y1 = box_y0 + box_h }

  local events = {}
  events[#events + 1] = ass_rect(0, 0, state.res_x, state.res_y, "06060A", "88")
  events[#events + 1] = ass_rounded_rect(box_x0, box_y0, box_x0 + box_w, box_y0 + box_h, 14, "16141A", "0C", "3C3848", "50")
  events[#events + 1] = ass_rounded_rect(box_x0 + 18, box_y0 + 1, box_x0 + box_w - 18, box_y0 + 5, 2, "BC9C1A", "00")

  local cx = box_x0 + pad
  local cy = box_y0 + pad

  events[#events + 1] = string.format(
    "{\\an7\\pos(%d,%d)\\q2\\fn%s\\fs32\\b1\\bord0\\shad0\\1c&HFFFFFF&}LinguaRead mpv Setup",
    cx, cy, opts.font_name
  )
  cy = cy + 38

  if state.active then
    local sl = find_language_by_id(state.language_id)
    local info = string.format("Active: %s  (%s)",
      utf8x.truncate(state.title, 44),
      sl and sl.name or state.language_code)
    events[#events + 1] = string.format(
      "{\\an7\\pos(%d,%d)\\q2\\fn%s\\fs22\\bord0\\shad0\\1c&HA8E0C0&}%s",
      cx, cy, opts.font_name, ass_escape(info)
    )
    cy = cy + 30
  else
    events[#events + 1] = string.format(
      "{\\an7\\pos(%d,%d)\\q2\\fn%s\\fs21\\bord0\\shad0\\1c&HB0B0BC&}Deliberate import: nothing syncs until you click [Start & Sync Episode to Library].",
      cx, cy, opts.font_name
    )
    cy = cy + 28
  end

  cy = cy + 8
  local inner_w = box_w - pad * 2
  local row_x1 = box_x0 + box_w - pad
  local btn_w = inner_w >= 340 and 32 or 26
  local btn_gap = 6
  local right_pad = 10
  local min_label_col = math.floor(inner_w * 0.46)
  local avail_ctrl = inner_w - min_label_col - 34
  local shared_val_w = math.max(52, math.min(324, avail_ctrl - btn_w * 2 - btn_gap * 2))
  local next_x1 = row_x1 - right_pad
  local next_x0 = next_x1 - btn_w
  local prev_x1 = next_x0 - btn_gap - shared_val_w - btn_gap
  local prev_x0 = prev_x1 - btn_w
  local val_cx = (prev_x1 + next_x0) / 2
  local live_hover_row = nil
  local live_hover_part = nil

  for i = 1, #rows do
    local r = rows[i]
    local selected = (i == state.menu_cursor)
    local ry0 = cy
    local ry1 = cy + row_h - 6
    r.rect = { x0 = cx, y0 = ry0, x1 = row_x1, y1 = ry1 }

    if selected then
      events[#events + 1] = ass_rounded_rect(cx, ry0, row_x1, ry1, 8, "342F28", "14", "6A604E", "58")
    elseif r.kind == "action" then
      events[#events + 1] = ass_rounded_rect(cx, ry0, row_x1, ry1, 8, "242026", "28", "3A3544", "68")
    end

    local text_color = selected and "FFE58F" or (r.kind == "action" and "FFFFFF" or "DCE0E5")
    if r.id == "start_sync" or r.id == "resync" then
      text_color = selected and "88FFAA" or "A8E6B8"
    elseif r.id == "stop_session" then
      text_color = selected and "8888FF" or "9999EE"
    end

    if r.kind == "cycle" then
      local raw_label = (selected and "> " or "  ") .. tostring(r.label or "")
      local max_label_w = math.max(40, (prev_x0 - 14) - (cx + 12))
      local display_label = raw_label
      local max_label_cps = utf8x.len(display_label)
      while max_label_cps > 4 and (utf8x.measure_px(display_label, 24) * 1.12) > max_label_w do
        max_label_cps = max_label_cps - 2
        display_label = utf8x.truncate(raw_label, max_label_cps)
      end
      events[#events + 1] = string.format(
        "{\\an7\\pos(%d,%d)\\q2\\fn%s\\fs24\\bord0\\shad0\\1c&H%s&}%s",
        cx + 12, ry0 + 7, opts.font_name, text_color, ass_escape(display_label)
      )

      local btn_y0 = ry0 + 4
      local btn_y1 = ry1 - 4
      local val_str = tostring(r.value or "")
      local display_val = val_str
      local max_text_w = math.max(36, shared_val_w - 8)
      local max_val_cps = utf8x.len(display_val)
      while max_val_cps > 3 and (utf8x.measure_px(display_val, 24) * 1.12) > max_text_w do
        max_val_cps = max_val_cps - 2
        display_val = utf8x.truncate(val_str, max_val_cps)
      end

      r.prev_rect = { x0 = math.max(cx, prev_x0 - 8), y0 = ry0, x1 = val_cx, y1 = ry1 }
      r.next_rect = { x0 = val_cx, y0 = ry0, x1 = row_x1, y1 = ry1 }

      local hover_prev = false
      local hover_next = false
      if state.mouse_in_window then
        if point_in_rect(state.mouse_vx, state.mouse_vy, r.prev_rect) then
          hover_prev = true
          live_hover_row = i
          live_hover_part = "prev"
        elseif point_in_rect(state.mouse_vx, state.mouse_vy, r.next_rect) then
          hover_next = true
          live_hover_row = i
          live_hover_part = "next"
        end
      end

      local btn_cy = (btn_y0 + btn_y1) / 2
      local prev_color = hover_prev and "FFFFFF" or (selected and "FFE58F" or "9EA4B0")
      local next_color = hover_next and "FFFFFF" or (selected and "FFE58F" or "9EA4B0")
      local val_color = selected and "FFFFFF" or "E8ECF2"

      events[#events + 1] = ass_rounded_rect(
        prev_x0, btn_y0, prev_x1, btn_y1, 6,
        hover_prev and "4A4236" or "25222A", hover_prev and "0C" or "20",
        hover_prev and "FFE58F" or (selected and "6A604E" or "3C3848"), hover_prev and "30" or "55"
      )
      events[#events + 1] = string.format(
        "{\\an5\\pos(%.1f,%.1f)\\q2\\fn%s\\fs23\\b1\\bord0\\shad0\\1c&H%s&}<",
        (prev_x0 + prev_x1) / 2, btn_cy, opts.font_name, prev_color
      )
      events[#events + 1] = string.format(
        "{\\an5\\pos(%.1f,%.1f)\\q2\\fn%s\\fs24\\b1\\bord0\\shad0\\1c&H%s&}%s",
        val_cx, btn_cy, opts.font_name, val_color, ass_escape(display_val)
      )
      events[#events + 1] = ass_rounded_rect(
        next_x0, btn_y0, next_x1, btn_y1, 6,
        hover_next and "4A4236" or "25222A", hover_next and "0C" or "20",
        hover_next and "FFE58F" or (selected and "6A604E" or "3C3848"), hover_next and "30" or "55"
      )
      events[#events + 1] = string.format(
        "{\\an5\\pos(%.1f,%.1f)\\q2\\fn%s\\fs23\\b1\\bord0\\shad0\\1c&H%s&}>",
        (next_x0 + next_x1) / 2, btn_cy, opts.font_name, next_color
      )
    else
      r.prev_rect = nil
      r.next_rect = nil
      events[#events + 1] = string.format(
        "{\\an7\\pos(%d,%d)\\q2\\fn%s\\fs24\\b1\\bord0\\shad0\\1c&H%s&}%s%s",
        cx + 12, ry0 + 7, opts.font_name, text_color, selected and "> " or "  ", ass_escape(tostring(r.label or ""))
      )
    end

    cy = cy + row_h
  end

  state.menu_hover_row = live_hover_row
  state.menu_hover_part = live_hover_part

  if state.menu_error then
    events[#events + 1] = string.format(
      "{\\an7\\pos(%d,%d)\\q2\\fn%s\\fs21\\bord0\\shad0\\1c&H6666FF&}%s",
      cx, cy + 4, opts.font_name, ass_escape(utf8x.truncate(state.menu_error, 88))
    )
    cy = cy + 40
  elseif state.menu_status then
    events[#events + 1] = string.format(
      "{\\an7\\pos(%d,%d)\\q2\\fn%s\\fs21\\bord0\\shad0\\1c&HA8E0C0&}%s",
      cx, cy + 4, opts.font_name, ass_escape(utf8x.truncate(state.menu_status, 88))
    )
    cy = cy + 40
  end

  local footer_txt = opts.hide_osc_during_session
    and "Arrows/Hover: move  |  Click/Wheel: change  |  BS: reset delay  |  Esc: close  |  Del: seekbar"
    or "Arrows/Hover: move  |  Click/Wheel: change  |  BS: reset delay  |  Esc: close"
  events[#events + 1] = string.format(
    "{\\an7\\pos(%d,%d)\\q2\\fn%s\\fs18\\bord0\\shad0\\1c&H9696A2&}%s",
    cx, cy + 8, opts.font_name, footer_txt
  )

  overlay_menu.data = table.concat(events, "\n")
  overlay_menu:update()
end

render_all = function()
  render_main_subtitles()
  render_popup()
  render_menu()
end

---------------------------------------------------------------------------
-- Dynamic OSD dimensions, mouse hit-testing, & mpv.net-safe keybind manager
---------------------------------------------------------------------------
point_in_rect = function(x, y, r)
  return r and x >= r.x0 and x <= r.x1 and y >= r.y0 and y <= r.y1
end

local function find_nearest_drag_token(cue_idx, vx, vy)
  if not cue_idx then return nil end
  local best = nil
  local best_dy = math.huge
  local best_dx = math.huge
  for i = 1, #state.token_rects do
    local tr = state.token_rects[i]
    if tr.cue_idx == cue_idx then
      if point_in_rect(vx, vy, tr) then
        return tr
      end
      local dy = 0
      if vy < tr.y0 then
        dy = tr.y0 - vy
      elseif vy > tr.y1 then
        dy = vy - tr.y1
      end
      local dx = 0
      if vx < tr.x0 then
        dx = tr.x0 - vx
      elseif vx > tr.x1 then
        dx = vx - tr.x1
      end
      if dy < best_dy or (dy == best_dy and dx < best_dx) then
        best = tr
        best_dy = dy
        best_dx = dx
      end
    end
  end
  return best
end

local function try_click_popup_button()
  if not state.popup or not state.popup.buttons then return false end
  for i = 1, #state.popup.buttons do
    local b = state.popup.buttons[i]
    if point_in_rect(state.mouse_vx, state.mouse_vy, b) then
      if b.action == "grade" then
        grade_active_word(b.val)
      elseif b.action == "sent" then
        fetch_lookup("word", true)
      elseif b.action == "ai" then
        fetch_lookup("context", false)
      elseif b.action == "ai_add" then
        fetch_ai_append()
      elseif b.action == "edit" then
        edit_translation()
      elseif b.action == "replay" then
        replay_current_cue()
      elseif b.action == "close" then
        close_popup()
      end
      return true
    end
  end
  return false
end

local function sync_mouse_pos_from_mpv()
  local mpos = mp.get_property_native("mouse-pos")
  if type(mpos) == "table" and type(mpos.x) == "number" and type(mpos.y) == "number"
     and state.osd_w > 0 and state.osd_h > 0 then
    local cx = math.max(0, math.min(state.osd_w, mpos.x))
    local cy = math.max(0, math.min(state.osd_h, mpos.y))
    state.mouse_vx = cx * (state.res_x / state.osd_w)
    state.mouse_vy = cy * (state.res_y / state.osd_h)
    state.mouse_in_window = (mpos.hover == true)
    return true
  end
  return false
end

local function on_mouse_click(_)
  if not state.menu_open then return end
  sync_mouse_pos_from_mpv()
  local mx, my = state.mouse_vx, state.mouse_vy
  for i = 1, #state.menu_rows do
    local r = state.menu_rows[i]
    if point_in_rect(mx, my, r.rect) then
      state.menu_cursor = i
      if r.kind == "cycle" then
        if point_in_rect(mx, my, r.prev_rect) then
          cycle_draft_field(r.id, -1)
        elseif point_in_rect(mx, my, r.next_rect) then
          cycle_draft_field(r.id, 1)
        elseif r.id == "sub_delay" or r.id == "ref_sub_delay" then
          render_menu()
        else
          cycle_draft_field(r.id, 1)
        end
      else
        activate_menu_row(i)
      end
      return
    end
  end
  if not point_in_rect(mx, my, state.menu_rect) then
    menu.close()
  end
end

local function on_mouse_left(ev, shift_held)
  if not ev then return end

  if ev.event == "press" then
    if state.menu_open then
      on_mouse_click(shift_held)
      return
    end
    if state.active and sync_mouse_pos_from_mpv() and state.mouse_in_window then
      recompute_hover_from_mouse()
    end
    if try_click_popup_button() then
      state.drag = nil
      return
    end
    if state.popup and point_in_rect(state.mouse_vx, state.mouse_vy, state.popup_rect) then
      return
    end
    if state.hover_cue_idx and state.hover_tok_idx then
      state.drag = nil
      if shift_held and state.popup and state.popup.cue_idx == state.hover_cue_idx then
        open_word_popup(state.hover_cue_idx, state.popup.anchor_idx, state.hover_tok_idx, state.popup.anchor_idx)
      else
        open_word_popup(state.hover_cue_idx, state.hover_tok_idx, state.hover_tok_idx, state.hover_tok_idx)
      end
      return
    end
    if state.popup then
      close_popup()
    end
    return
  end

  if ev.event == "down" then
    if state.menu_open then
      on_mouse_click(shift_held)
      return
    end
    if state.active and sync_mouse_pos_from_mpv() and state.mouse_in_window then
      recompute_hover_from_mouse()
    end

    if try_click_popup_button() then
      state.drag = nil
      return
    end

    if state.popup and point_in_rect(state.mouse_vx, state.mouse_vy, state.popup_rect) then
      return
    end

    if state.hover_cue_idx and state.hover_tok_idx then
      if shift_held and state.popup and state.popup.cue_idx == state.hover_cue_idx then
        state.drag = nil
        open_word_popup(state.hover_cue_idx, state.popup.anchor_idx, state.hover_tok_idx, state.popup.anchor_idx)
        return
      end

      state.drag = {
        cue_idx = state.hover_cue_idx,
        anchor_idx = state.hover_tok_idx,
        current_idx = state.hover_tok_idx,
        start_vx = state.mouse_vx,
        start_vy = state.mouse_vy,
        moved = false,
      }
      msg.verbose(string.format("Drag start: cue=%s anchor=%s", tostring(state.drag.cue_idx), tostring(state.drag.anchor_idx)))
      update_keybindings()
      render_all()
      return
    end

    if state.popup then
      close_popup()
    elseif state.drag then
      state.drag = nil
      update_keybindings()
      render_all()
    end
    return
  end

  if ev.event ~= "up" or not state.drag then return end
  local d = state.drag
  state.drag = nil
  if not ev.canceled and state.active and not state.menu_open and state.cues[d.cue_idx]
     and (state.live_fallback or d.cue_idx == state.current_cue_idx) then
    if sync_mouse_pos_from_mpv() then
      local dtok = find_nearest_drag_token(d.cue_idx, state.mouse_vx, state.mouse_vy)
      if dtok then
        d.current_idx = dtok.tok_idx
      end
    end
    msg.verbose(string.format("Drag commit: cue=%s anchor=%s current=%s",
      tostring(d.cue_idx), tostring(d.anchor_idx), tostring(d.current_idx)))
    open_word_popup(d.cue_idx, d.anchor_idx, d.current_idx, d.anchor_idx)
  else
    msg.verbose(string.format("Drag cancel: cue=%s canceled=%s",
      tostring(d.cue_idx), tostring(ev.canceled)))
    if not state.popup and opts.pause_on_hover and state.paused_by_hover and not state.hover_in_sub_zone then
      release_script_pause_if_owned()
    end
    update_keybindings()
    render_all()
  end
end

local function reset_modal_delay_field(field_id)
  if state.menu_busy or not state.menu_draft then return end
  local d = state.menu_draft
  if field_id == "sub_delay" then
    d.sub_delay = 0
  elseif field_id == "ref_sub_delay" and d.ref_track_id ~= nil then
    d.ref_sub_delay = 0
    d.ref_track_touched = true
    d.ref_track_auto = false
  else
    return
  end
  state.menu_confirm_resync = false
  build_menu_rows()
  render_all()
end

local MODAL_BINDINGS = {
  { "ESC", "lr-modal-esc", function() menu.close() end },
  { "ENTER", "lr-modal-enter", function() activate_menu_row(state.menu_cursor) end },
  { "UP", "lr-modal-up", function()
      if #state.menu_rows == 0 then return end
      state.menu_cursor = ((state.menu_cursor - 2) % #state.menu_rows) + 1
      render_menu()
    end, { repeatable = true } },
  { "DOWN", "lr-modal-down", function()
      if #state.menu_rows == 0 then return end
      state.menu_cursor = (state.menu_cursor % #state.menu_rows) + 1
      render_menu()
    end, { repeatable = true } },
  { "LEFT", "lr-modal-left", function()
      local row = state.menu_rows[state.menu_cursor]
      if row and row.kind == "cycle" then cycle_draft_field(row.id, -1) end
    end, { repeatable = true } },
  { "RIGHT", "lr-modal-right", function()
      local row = state.menu_rows[state.menu_cursor]
      if row and row.kind == "cycle" then cycle_draft_field(row.id, 1) end
    end, { repeatable = true } },
  { "WHEEL_UP", "lr-modal-wup", function()
      if #state.menu_rows == 0 then return end
      local row = state.menu_rows[state.menu_cursor]
      if row and row.kind == "cycle" then
        cycle_draft_field(row.id, -1)
      else
        state.menu_cursor = ((state.menu_cursor - 2) % #state.menu_rows) + 1
        render_menu()
      end
    end },
  { "WHEEL_DOWN", "lr-modal-wdown", function()
      if #state.menu_rows == 0 then return end
      local row = state.menu_rows[state.menu_cursor]
      if row and row.kind == "cycle" then
        cycle_draft_field(row.id, 1)
      else
        state.menu_cursor = (state.menu_cursor % #state.menu_rows) + 1
        render_menu()
      end
    end },
  { "MBTN_LEFT", "lr-modal-click", function() on_mouse_click(false) end },
  { "MBTN_LEFT_DBL", "lr-modal-dblclick", function() end },
  { "BS", "lr-modal-bs", function()
      if state.menu_busy or not state.menu_draft then return end
      local row = state.menu_rows[state.menu_cursor]
      if row and (row.id == "sub_delay" or row.id == "ref_sub_delay") then
        reset_modal_delay_field(row.id)
      end
    end },
  { "z", "lr-modal-sub-delay-down", function() cycle_draft_field("sub_delay", -1) end, { repeatable = true } },
  { "Z", "lr-modal-sub-delay-up", function() cycle_draft_field("sub_delay", 1) end, { repeatable = true } },
  { "Ctrl+z", "lr-modal-sub-delay-reset", function() reset_modal_delay_field("sub_delay") end },
  { "Alt+z", "lr-modal-ref-delay-down", function()
      if state.menu_draft and state.menu_draft.ref_track_id ~= nil then
        cycle_draft_field("ref_sub_delay", -1)
      end
    end, { repeatable = true } },
  { "Alt+Z", "lr-modal-ref-delay-up", function()
      if state.menu_draft and state.menu_draft.ref_track_id ~= nil then
        cycle_draft_field("ref_sub_delay", 1)
      end
    end, { repeatable = true } },
  { "Ctrl+Alt+z", "lr-modal-ref-delay-reset", function() reset_modal_delay_field("ref_sub_delay") end },
}

local SESSION_BINDINGS = {
  { "v", "lr-session-ref-mode", cycle_ref_mode },
  { "a", "lr-session-cue-pause", toggle_pause_at_cue_end },
  { "z", "lr-session-sub-delay-down", function() adjust_study_sub_delay(-get_sub_delay_step()) end, { repeatable = true } },
  { "Z", "lr-session-sub-delay-up", function() adjust_study_sub_delay(get_sub_delay_step()) end, { repeatable = true } },
  { "Ctrl+z", "lr-session-sub-delay-reset", reset_study_sub_delay },
  { "Alt+z", "lr-session-ref-delay-down", function() adjust_ref_sub_delay(-get_sub_delay_step()) end, { repeatable = true } },
  { "Alt+Z", "lr-session-ref-delay-up", function() adjust_ref_sub_delay(get_sub_delay_step()) end, { repeatable = true } },
  { "Ctrl+Alt+z", "lr-session-ref-delay-reset", reset_ref_sub_delay },
}

local CUE_SEEK_LEFT_BINDINGS = {
  { "LEFT", "lr-cue-seek-left", function() seek_by_cue(-1) end, { repeatable = true } },
  { "Shift+LEFT", "lr-plain-seek-left", function() seek_relative_plain(-5) end, { repeatable = true } },
}

local CUE_SEEK_RIGHT_BINDINGS = {
  { "RIGHT", "lr-cue-seek-right", function() seek_by_cue(1) end, { repeatable = true } },
  { "Shift+RIGHT", "lr-plain-seek-right", function() seek_relative_plain(5) end, { repeatable = true } },
}

local MOUSE_SELECT_SECTION = "linguaread_mouse_select_" .. mp.get_script_name()

local WORD_HOVER_BINDINGS = {
  { "1", "lr-whover-1", function() grade_active_word(1) end },
  { "2", "lr-whover-2", function() grade_active_word(2) end },
  { "3", "lr-whover-3", function() grade_active_word(3) end },
  { "4", "lr-whover-4", function() grade_active_word(4) end },
  { "5", "lr-whover-5", function() grade_active_word(5) end },
  { "i", "lr-whover-6", function() grade_active_word(6) end },
  { "r", "lr-whover-replay", replay_current_cue },
}

local DRAG_BINDINGS = {
  { "ESC", "lr-drag-esc", function()
      if state.drag then
        state.drag = nil
        if not state.popup and opts.pause_on_hover and state.paused_by_hover and not state.hover_in_sub_zone then
          release_script_pause_if_owned()
        end
        update_keybindings()
        render_all()
      end
    end },
}

local POPUP_BINDINGS = {
  { "WHEEL_UP", "lr-popup-wup", function() step_word_status(-1) end },
  { "WHEEL_DOWN", "lr-popup-wdown", function() step_word_status(1) end },
  { "LEFT", "lr-popup-left", function() adjust_phrase_selection(-1) end, { repeatable = true } },
  { "RIGHT", "lr-popup-right", function() adjust_phrase_selection(1) end, { repeatable = true } },
  { "[", "lr-popup-shrink", function() adjust_phrase_selection(-1) end, { repeatable = true } },
  { "]", "lr-popup-expand", function() adjust_phrase_selection(1) end, { repeatable = true } },
  { "1", "lr-grade-1", function() grade_active_word(1) end },
  { "2", "lr-grade-2", function() grade_active_word(2) end },
  { "3", "lr-grade-3", function() grade_active_word(3) end },
  { "4", "lr-grade-4", function() grade_active_word(4) end },
  { "5", "lr-grade-5", function() grade_active_word(5) end },
  { "i", "lr-grade-6", function() grade_active_word(6) end },
  { "t", "lr-lookup-sent", function() fetch_lookup("word", true) end },
  { "e", "lr-lookup-ai", function() fetch_lookup("context", false) end },
  { "E", "lr-lookup-ai-add", fetch_ai_append },
  { "w", "lr-edit-translation", edit_translation },
  { "r", "lr-replay-cue", replay_current_cue },
  { "ESC", "lr-popup-esc", close_popup },
}

local function attach_bindings(list)
  for i = 1, #list do
    local b = list[i]
    mp.add_forced_key_binding(b[1], b[2], b[3], b[4])
  end
end

local function detach_bindings(list)
  for i = 1, #list do
    mp.remove_key_binding(list[i][2])
  end
end

update_keybindings = function()
  local typing = state.text_input_active
  local want_modal = state.menu_open
  local want_session = (not want_modal) and state.active and not typing
  local want_drag = want_session and (state.drag ~= nil)
  local want_popup = want_session and (not want_drag) and (state.popup ~= nil)
  local want_word_hover = want_session and (not want_drag) and (not want_popup) and (state.hover_tok_idx ~= nil)
  local want_mouse_select = want_session and (state.hover_in_sub_zone or (state.hover_tok_idx ~= nil) or (state.popup ~= nil) or (state.drag ~= nil))
  local cue_mode = get_cue_seek_mode()
  local want_cue_seek = want_session and (not want_drag) and (not want_popup) and (not state.live_fallback) and (cue_mode ~= "off")

  if not want_modal and state.modal_keys_bound then
    detach_bindings(MODAL_BINDINGS)
    state.modal_keys_bound = false
  end
  if not want_session and state.session_keys_bound then
    detach_bindings(SESSION_BINDINGS)
    state.session_keys_bound = false
  end
  if (not want_cue_seek or state.cue_seek_bound_mode ~= cue_mode) and state.cue_seek_keys_bound then
    detach_bindings(CUE_SEEK_LEFT_BINDINGS)
    if state.cue_seek_bound_mode == "both" then
      detach_bindings(CUE_SEEK_RIGHT_BINDINGS)
    end
    state.cue_seek_keys_bound = false
    state.cue_seek_bound_mode = nil
  end
  if not want_word_hover and state.word_hover_keys_bound then
    detach_bindings(WORD_HOVER_BINDINGS)
    state.word_hover_keys_bound = false
  end
  if not want_popup and state.popup_keys_bound then
    detach_bindings(POPUP_BINDINGS)
    state.popup_keys_bound = false
  end
  if not want_drag and state.drag_keys_bound then
    detach_bindings(DRAG_BINDINGS)
    state.drag_keys_bound = false
  end
  if not want_mouse_select and state.mouse_select_keys_bound then
    mp.commandv("disable-section", MOUSE_SELECT_SECTION)
    state.mouse_select_keys_bound = false
  end

  if want_session and not state.session_keys_bound then
    attach_bindings(SESSION_BINDINGS)
    state.session_keys_bound = true
  end
  if want_cue_seek and not state.cue_seek_keys_bound then
    attach_bindings(CUE_SEEK_LEFT_BINDINGS)
    if cue_mode == "both" then
      attach_bindings(CUE_SEEK_RIGHT_BINDINGS)
    end
    state.cue_seek_keys_bound = true
    state.cue_seek_bound_mode = cue_mode
  end
  if want_mouse_select and not state.mouse_select_keys_bound then
    mp.commandv("enable-section", MOUSE_SELECT_SECTION, "allow-hide-cursor")
    state.mouse_select_keys_bound = true
  end
  if want_word_hover and not state.word_hover_keys_bound then
    attach_bindings(WORD_HOVER_BINDINGS)
    state.word_hover_keys_bound = true
  end
  if want_popup and not state.popup_keys_bound then
    attach_bindings(POPUP_BINDINGS)
    state.popup_keys_bound = true
  end
  if want_drag and not state.drag_keys_bound then
    attach_bindings(DRAG_BINDINGS)
    state.drag_keys_bound = true
  end
  if want_modal and not state.modal_keys_bound then
    attach_bindings(MODAL_BINDINGS)
    state.modal_keys_bound = true
  end
  set_window_dragging_suppressed(want_mouse_select)
end

local function sync_overlay_dimensions()
  local w, h = mp.get_osd_size()
  if not w or w <= 0 then w = 1280 end
  if not h or h <= 0 then h = 720 end
  state.osd_w = w
  state.osd_h = h
  state.res_y = 1080
  state.res_x = math.max(1, math.floor(1080 * w / h + 0.5))

  overlay_main.res_x = state.res_x
  overlay_main.res_y = state.res_y
  overlay_popup.res_x = state.res_x
  overlay_popup.res_y = state.res_y
  overlay_menu.res_x = state.res_x
  overlay_menu.res_y = state.res_y

  render_all()
end

recompute_hover_from_mouse = function()
  if not state.mouse_in_window or state.menu_open or not state.active then
    return false
  end

  local vx = state.mouse_vx
  local vy = state.mouse_vy
  local prev_tok = state.hover_tok_idx
  local prev_zone = state.hover_in_sub_zone
  local prev_btn = state.hover_button_idx
  local drag_changed = false

  if state.drag then
    local dtok = find_nearest_drag_token(state.drag.cue_idx, vx, vy)
    if dtok and dtok.tok_idx ~= state.drag.current_idx then
      state.drag.current_idx = dtok.tok_idx
      state.drag.moved = true
      drag_changed = true
    end
  end

  state.hover_cue_idx = nil
  state.hover_tok_idx = nil
  state.hover_in_sub_zone = point_in_rect(vx, vy, state.sub_zone_rect)
  state.hover_button_idx = nil

  if state.popup and state.popup.buttons then
    for i = 1, #state.popup.buttons do
      if point_in_rect(vx, vy, state.popup.buttons[i]) then
        state.hover_button_idx = i
        break
      end
    end
  end

  for i = 1, #state.token_rects do
    local tr = state.token_rects[i]
    if point_in_rect(vx, vy, tr) then
      state.hover_cue_idx = tr.cue_idx
      state.hover_tok_idx = tr.tok_idx
      break
    end
  end

  if opts.pause_on_hover and not state.popup and not state.drag then
    if state.hover_in_sub_zone and not prev_zone then
      ensure_script_pause(true)
    elseif not state.hover_in_sub_zone and prev_zone and state.paused_by_hover then
      release_script_pause_if_owned()
    end
  end

  return prev_tok ~= state.hover_tok_idx or prev_zone ~= state.hover_in_sub_zone or prev_btn ~= state.hover_button_idx or drag_changed
end

local function on_mouse_pos(_, mpos)
  if not mpos or not mpos.hover or state.osd_w <= 0 or state.osd_h <= 0 then
    state.mouse_in_window = false
    if state.drag and state.active and not state.menu_open and state.osd_w > 0 and state.osd_h > 0 then
      local hover_cleared = (state.hover_cue_idx ~= nil or state.hover_tok_idx ~= nil or state.hover_in_sub_zone or state.hover_button_idx ~= nil)
      state.hover_cue_idx = nil
      state.hover_tok_idx = nil
      state.hover_in_sub_zone = false
      state.hover_button_idx = nil
      local drag_changed = false
      if type(mpos) == "table" and type(mpos.x) == "number" and type(mpos.y) == "number" then
        local cx = math.max(0, math.min(state.osd_w, mpos.x))
        local cy = math.max(0, math.min(state.osd_h, mpos.y))
        state.mouse_vx = cx * (state.res_x / state.osd_w)
        state.mouse_vy = cy * (state.res_y / state.osd_h)
        local dtok = find_nearest_drag_token(state.drag.cue_idx, state.mouse_vx, state.mouse_vy)
        if dtok and dtok.tok_idx ~= state.drag.current_idx then
          state.drag.current_idx = dtok.tok_idx
          state.drag.moved = true
          drag_changed = true
        end
      end
      if hover_cleared then
        update_keybindings()
      end
      if hover_cleared or drag_changed then
        render_all()
      end
      return
    end
    local menu_hover_cleared = (state.menu_open and (state.menu_hover_row ~= nil or state.menu_hover_part ~= nil))
    state.menu_hover_row = nil
    state.menu_hover_part = nil
    local had_drag = (state.drag ~= nil)
    state.drag = nil
    if had_drag or state.hover_tok_idx or state.hover_in_sub_zone or state.hover_button_idx then
      state.hover_cue_idx = nil
      state.hover_tok_idx = nil
      state.hover_in_sub_zone = false
      state.hover_button_idx = nil
      if opts.pause_on_hover and state.paused_by_hover and not state.popup and not state.menu_open then
        release_script_pause_if_owned()
      end
      update_keybindings()
      render_all()
    elseif menu_hover_cleared then
      render_menu()
    end
    return
  end

  state.mouse_in_window = true
  state.mouse_vx = mpos.x * (state.res_x / state.osd_w)
  state.mouse_vy = mpos.y * (state.res_y / state.osd_h)

  if state.menu_open then
    local new_cursor = state.menu_cursor
    local new_hover_row = nil
    local new_part = nil
    for i = 1, #state.menu_rows do
      local r = state.menu_rows[i]
      if point_in_rect(state.mouse_vx, state.mouse_vy, r.rect) then
        new_cursor = i
        if r.kind == "cycle" then
          if point_in_rect(state.mouse_vx, state.mouse_vy, r.prev_rect) then
            new_hover_row = i
            new_part = "prev"
          elseif point_in_rect(state.mouse_vx, state.mouse_vy, r.next_rect) then
            new_hover_row = i
            new_part = "next"
          end
        end
        break
      end
    end
    if new_cursor ~= state.menu_cursor or new_hover_row ~= state.menu_hover_row or new_part ~= state.menu_hover_part then
      state.menu_cursor = new_cursor
      state.menu_hover_row = new_hover_row
      state.menu_hover_part = new_part
      render_menu()
    end
    return
  end

  if recompute_hover_from_mouse() then
    update_keybindings()
    render_all()
  end
end

---------------------------------------------------------------------------
-- Playback time-pos, pause, end-file, shutdown observers
---------------------------------------------------------------------------
sync_cues_for_pos = function(pos, allow_cue_end_pause, force_render)
  if not state.active then return false end
  if type(pos) ~= "number" then
    pos = mp.get_property_native("time-pos")
  end
  if type(pos) ~= "number" then
    pos = state.last_known_pos
  end
  if type(pos) ~= "number" then return false end
  if pos >= 0 then
    state.last_known_pos = pos
  end
  if state.live_fallback then return false end

  local study_t = pos - (state.sub_delay or 0)
  local matches = find_cues_at_time(state.cues, study_t)
  local new_idx = #matches > 0 and matches[#matches] or nil

  if allow_cue_end_pause and state.pause_at_cue_end and new_idx and state.cue_end_paused_idx ~= new_idx then
    local c = state.cues[new_idx]
    if c and study_t >= (c.endSeconds - 0.05) and not mp.get_property_native("pause") then
      state.cue_end_paused_idx = new_idx
      mp.set_property_native("pause", true)
    end
  end

  local ref_key = ""
  if state.ref_mode ~= "hidden" and #state.ref_cues > 0 then
    local ref_t = pos - (state.ref_sub_delay or 0)
    local ref_matches = find_cues_at_time(state.ref_cues, ref_t)
    if #ref_matches > 0 then
      ref_key = table.concat(ref_matches, ",")
    end
  end

  local cue_changed = (new_idx ~= state.current_cue_idx)
  local ref_changed = (ref_key ~= state.current_ref_key)
  local had_hover = (state.hover_tok_idx ~= nil or state.hover_in_sub_zone or state.drag ~= nil)
  if cue_changed or ref_changed or force_render then
    if cue_changed then
      state.current_cue_idx = new_idx
      state.cue_end_paused_idx = nil
      state.hover_cue_idx = nil
      state.hover_tok_idx = nil
      if state.drag and state.drag.cue_idx ~= new_idx then
        state.drag = nil
      end
    end
    state.current_ref_key = ref_key
    render_main_subtitles()
    local hover_changed = recompute_hover_from_mouse()
    if hover_changed or (cue_changed and had_hover) then
      update_keybindings()
      render_all()
    elseif force_render then
      render_popup()
      render_menu()
    elseif (cue_changed and not state.popup) or (ref_changed and (state.popup ~= nil or state.hover_tok_idx ~= nil)) then
      render_popup()
    end
    return true
  end
  return false
end

local function on_time_pos(_, pos)
  if not state.active then return end
  if type(pos) ~= "number" then return end
  sync_cues_for_pos(pos, true, false)
end

local function on_pause_change(_, paused)
  local is_paused = paused == true
  if not is_paused then
    state.paused_by_script = false
    state.paused_by_hover = false
    state.paused_by_menu = false
  end

  if not state.active then return end

  if is_paused then
    accumulate_listening_now()
    state.is_playing = false
    state.play_wall_start = nil
    flush_listening_and_progress(true)
  else
    state.is_playing = true
    state.play_wall_start = mp.get_time()
  end

  if state.ref_mode == "peek" then
    render_all()
  end
end

local function on_live_sub_text(_, val)
  if not state.active or not state.live_fallback then return end
  local next_text = trim(val or "")
  local text_changed = (next_text ~= state.live_sub_text)
  local had_popup = (text_changed and state.popup ~= nil)
  local had_hover = (state.hover_tok_idx ~= nil or state.hover_in_sub_zone or (text_changed and state.drag ~= nil) or had_popup)
  state.live_sub_text = next_text
  state.hover_cue_idx = nil
  state.hover_tok_idx = nil
  if text_changed then
    state.drag = nil
  end
  if had_popup then
    cancel_text_input()
    state.popup = nil
    state.popup_rect = nil
    state.hover_button_idx = nil
  end
  render_main_subtitles()
  local hover_changed = recompute_hover_from_mouse()
  if hover_changed or had_hover then
    update_keybindings()
    render_all()
  elseif not state.popup then
    render_popup()
  end
end

local function on_sub_delay_change(_, val)
  local cur = mp.get_property_number("sub-delay")
  if type(cur) ~= "number" then
    cur = val
  end
  if type(cur) ~= "number" then return end
  local norm = normalize_delay(cur)
  if math.abs(norm - (state.sub_delay or 0)) < 0.0005 then return end
  state.sub_delay = norm
  if state.active then
    clear_cue_seek_chain()
    sync_cues_for_pos(nil, false, false)
    if not state.menu_open then
      show_toast(format_delay_toast("Sub delay", norm), 1.8)
    end
  end
end

local function on_secondary_sub_delay_change(_, val)
  local cur = mp.get_property_number("secondary-sub-delay")
  if type(cur) ~= "number" then
    cur = val
  end
  if type(cur) ~= "number" then return end
  state.secondary_sub_delay_supported = true
  local norm = normalize_delay(cur)
  if math.abs(norm - (state.ref_sub_delay or 0)) < 0.0005 then return end
  state.ref_sub_delay = norm
  if state.active then
    sync_cues_for_pos(nil, false, false)
    if not state.menu_open then
      local hint = ""
      if #state.ref_cues == 0 then
        hint = " (select Reference Sub Track in Ctrl+l)"
      elseif state.ref_mode == "hidden" then
        hint = " (hidden; press v)"
      end
      show_toast(format_delay_toast("Ref sub delay", norm, hint), 2.0)
    end
  end
end

---------------------------------------------------------------------------
-- Registration (NO observers on sid / secondary-sid / track-list / file-loaded)
---------------------------------------------------------------------------
do
  local script_name = mp.get_script_name()
  mp.add_key_binding(nil, "lr-mouse-left", function(ev) on_mouse_left(ev, false) end, { complex = true })
  mp.add_key_binding(nil, "lr-mouse-shift-left", function(ev) on_mouse_left(ev, true) end, { complex = true })
  local mouse_select_cfg = table.concat({
    "MBTN_LEFT script-binding " .. script_name .. "/lr-mouse-left",
    "MBTN_LEFT_DBL ignore",
    "Shift+MBTN_LEFT script-binding " .. script_name .. "/lr-mouse-shift-left",
    "Shift+MBTN_LEFT_DBL ignore",
  }, "\n")
  mp.commandv("define-section", MOUSE_SELECT_SECTION, mouse_select_cfg, "force")
end

do
  -- mpv.net can disable default bindings, including regular Lua key bindings.
  local bind_menu = mp.get_property_bool("input-default-bindings", true)
    and mp.add_key_binding or mp.add_forced_key_binding
  bind_menu("Ctrl+l", "open-menu", menu.toggle)
end

mp.observe_property("osd-dimensions", "native", function()
  sync_overlay_dimensions()
end)

mp.observe_property("mouse-pos", "native", on_mouse_pos)
mp.observe_property("time-pos", "number", on_time_pos)
mp.observe_property("pause", "bool", on_pause_change)
mp.observe_property("sub-text", "string", on_live_sub_text)
mp.observe_property("sub-delay", "number", on_sub_delay_change)
mp.observe_property("secondary-sub-delay", "number", on_secondary_sub_delay_change)

mp.register_event("end-file", function(ev)
  state.sync_seq = state.sync_seq + 1
  state.session_gen = state.session_gen + 1
  if state.menu_open then
    menu.close()
  end
  if state.active then
    local is_quit = (type(ev) == "table" and ev.reason == "quit")
    stop_session(nil, is_quit)
  end
  if not state.secondary_sub_delay_supported then
    state.ref_sub_delay = 0
  end
end)

mp.register_event("shutdown", function()
  if state.active then
    flush_listening_and_progress(true, true)
    restore_native_subs()
  end
  set_osc_suppressed(false)
  set_window_dragging_suppressed(false)
  net.cleanup_temp_files()
end)

sync_overlay_dimensions()

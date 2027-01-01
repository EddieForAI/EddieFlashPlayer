-- ============================================================================
-- VideoPlayer 可视反馈覆盖层（V0.5.2-R1 R7）
--
-- 通道：user-data/vp/fb（JSON 字符串，C# 工作线程写入）；
-- 绘制：mpv osd overlay（ass-events）——细蓝边框、内部透明、实时更新；
--       不新建独立顶层窗口、不干预系统焦点、不用系统鼠标钩子。
--
-- 消息类型：
--   {"t":"rect","x0","y0","x1","y1","cw","ch"}  Ctrl 框选实时矩形
--   {"t":"pan","vx0","vy0","vx1","vy1","fx0","fy0","fx1","fy1","of","cw","ch"}
--        Alt 拖移可视范围：可见矩形 + 画面超出视口时的全画面示意框
--   {"t":"clear"}  手势结束/取消清理
--
-- 坐标空间：消息携带客户区尺寸 cw/ch；本脚本按 mp.get_osd_size()
-- 与 cw/ch 的比例映射到 osd 空间绘制。
--
-- 实现注意（实测，mpv 0.41 / libmpv）：
-- - mp.utils 全局字段为 nil，须 require（与 select.lua/stats.lua 同法）；
-- - assdraw 无 draw_line，API 为 draw_start/move_to/line_to/rect_cw/draw_stop；
-- - 冒号调用已含 self，不得再多传 ass 参数；
-- - 同一 overlay 内绘制第二个矩形时坐标错位（首矩形正确、后续 Y 偏移约
--   +520，与事件/路径分段方式无关），故每个矩形使用独立 overlay（共三个：
--   可见矩形 / 全画面示意框 / 视口位置框）。
-- ============================================================================

local assdraw = require "mp.assdraw"
local utils = require "mp.utils"

-- 蓝色（RGB 90,190,255 → ASS &HBBGGRR& = &HFFBE5A&）
local COLOR_BLUE = "FFBE5A"
local LINE_WIDTH = 3

local overlays = {}

for i = 1, 3 do
    local ov = mp.create_osd_overlay("ass-events")
    ov.z = 20 + i
    overlays[i] = ov
end

local function diag(text)
    local f = io.open("C:\\ai\\ReverseEngineering\\Projects\\videoplayer" ..
        "\\logs\\v052\\diag-lua.txt", "a")
    if f then
        f:write(os.date("!%H:%M:%S") .. " " .. text .. "\n")
        f:close()
    end
end

local function set_overlay(ov, x0, y0, x1, y1, width, osdW, osdH)
    if x0 == nil then
        if ov.data ~= "" then
            ov.data = ""
            ov:update()
        end
        return
    end

    if x1 < x0 then x0, x1 = x1, x0 end
    if y1 < y0 then y0, y1 = y1, y0 end

    local ass = assdraw.ass_new()
    ass:append("{\\bord0\\shad0\\1c&H" .. COLOR_BLUE .. "&\\1a&H00&}")
    ass:draw_start()
    ass:rect_cw(x0, y0, x1, y0 + width)                 -- 上横条
    ass:rect_cw(x0, y1 - width, x1, y1)                 -- 下横条
    ass:rect_cw(x0, y0 + width, x0 + width, y1 - width) -- 左竖条
    ass:rect_cw(x1 - width, y0 + width, x1, y1 - width) -- 右竖条
    ass:draw_stop()

    ov.res_x = osdW
    ov.res_y = osdH
    ov.data = ass.text
    ov:update()
end

local function clear()
    for i = 1, 3 do
        local ov = overlays[i]
        if ov.data ~= "" then
            ov.data = ""
            ov:update()
        end
    end
end

local function render()
    local ok, err = pcall(render_inner)

    if not ok then
        diag("RENDER EX " .. tostring(err))
    end
end

function render_inner()
    local raw = mp.get_property_native("user-data/vp/fb") or ""

    if raw == "" then
        clear()
        return
    end

    local ok, msg = pcall(utils.parse_json, raw)

    if not ok or msg == nil or msg.t == nil then
        diag("PARSE FAIL raw=" .. raw:sub(1, 80))
        clear()
        return
    end

    if msg.t == "clear" then
        clear()
        return
    end

    local osdW, osdH = mp.get_osd_size()

    if not osdW or osdW <= 0 then
        diag("OSD SIZE 0")
        clear()
        return
    end

    local cw = msg.cw or osdW
    local ch = msg.ch or osdH
    local sx = osdW / cw
    local sy = osdH / ch

    -- 矩形规格列表：{x0, y0, x1, y1, width}（osd 空间）
    local rects = {}

    if msg.t == "rect" then
        rects[1] = { msg.x0 * sx, msg.y0 * sy, msg.x1 * sx, msg.y1 * sy,
            LINE_WIDTH }
    elseif msg.t == "pan" then
        -- 可见矩形边框
        rects[1] = { msg.vx0 * sx, msg.vy0 * sy, msg.vx1 * sx, msg.vy1 * sy,
            LINE_WIDTH }

        -- 画面超出视口：右上角小型视口示意框（全画面范围 + 视口位置）
        if msg.of == 1 then
            local fw = msg.fx1 - msg.fx0
            local fh = msg.fy1 - msg.fy0

            if fw > 0 and fh > 0 then
                local box = 110
                local scale = math.min(box / fw, box / fh)
                local bx = osdW - box - 14
                local by = 14

                rects[2] = { bx, by, bx + fw * scale, by + fh * scale,
                    LINE_WIDTH - 1 }

                -- 视口在全画面内的位置（示意框内裁剪绘制）
                local ix0 = bx + (0 - msg.fx0) * scale
                local iy0 = by + (0 - msg.fy0) * scale
                local iw = msg.cw * scale
                local ih = msg.ch * scale

                local cx0 = math.max(bx, ix0)
                local cy0 = math.max(by, iy0)
                local cx1 = math.min(bx + fw * scale, ix0 + iw)
                local cy1 = math.min(by + fh * scale, iy0 + ih)

                if cx1 > cx0 and cy1 > cy0 then
                    rects[3] = { cx0, cy0, cx1, cy1, LINE_WIDTH - 2 }
                end
            end
        end
    end

    for i = 1, 3 do
        local r = rects[i]
        if r then
            set_overlay(overlays[i], r[1], r[2], r[3], r[4], r[5], osdW, osdH)
        else
            set_overlay(overlays[i], nil, 0, 0, 0, 0, osdW, osdH)
        end
    end
end

mp.observe_property("user-data/vp/fb", "string", render)
mp.register_idle(function() end)

render()

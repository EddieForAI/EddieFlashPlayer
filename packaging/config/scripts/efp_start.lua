-- 在首帧显示前定位。异步探测带单次编号，超时或换片后忽略旧结果。
local pending, reason, serial = nil, nil, 0
local function start_at(seconds, fallback)
    if fallback then mp.set_property("file-local-options/hr-seek", "no") end
    if not mp.set_property_number("file-local-options/start", seconds) then
        if not mp.set_property("file-local-options/start", string.format("%.6f", seconds)) then
            reason = "无法设置起播位置"
        end
    end
end

local function finish(id, result)
    if not pending or pending.id ~= id then return end
    local p = pending
    pending = nil
    p.timer:kill()
    if result == "failed" then
        reason = "无法比较相邻关键帧，已改用普通关键帧定位"
        start_at(p.target, true)
    elseif tonumber(result) then
        start_at(tonumber(result), false)
    end
    p.hook:cont()
end
mp.register_script_message("result", finish)

mp.add_hook("on_preloaded", 50, function(hook)
    reason = nil
    local setting = mp.get_property_native("user-data/efp/start", "off")
    if setting == "off" then return end
    local duration = mp.get_property_number("duration", 0)
    if not mp.get_property_bool("seekable", false) then reason = "媒体不支持跳转"; return end
    if duration <= 0 then reason = "无法获取时长"; return end
    local target = tonumber(setting)
    if not target then target = duration * (tonumber(setting:match("^(.-)%%$")) or 0) / 100 end
    if target >= duration then
        start_at(0, false)
        reason = "目标时间超出视频时长，已从头播放"
        return
    end
    if target == 0 then start_at(0, false); return end
    serial = serial + 1
    local id = tostring(serial)
    hook:defer()
    pending = {hook=hook, id=id, target=target, timer=mp.add_timeout(2.3, function() finish(id, "failed") end)}
    mp.commandv("script-message-to", "mpvnet", "probe-start", id, tostring(target))
end)
mp.register_event("file-loaded", function()
    if not reason then return end
    local msg, path = reason, mp.get_property("path")
    mp.add_timeout(0.35, function()
        if mp.get_property("path") == path then
            mp.osd_message("自动定位失效：" .. msg, 3)
        end
    end)
end)

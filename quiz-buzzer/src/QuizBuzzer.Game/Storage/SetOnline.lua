-- Records whether a buzzer is connected. Redis runs this as one indivisible step, so the game cannot end in the middle
-- and be created again by the increase of its version.
--
-- KEYS: set of connected buzzers, the buzzer's key, which holds the ID of its game
-- ARGV: buzzer ID, 1 if it is connected or 0 if not, channel for announcing changes

local changed
if ARGV[2] == '1' then
    changed = redis.call('SADD', KEYS[1], ARGV[1])
else
    changed = redis.call('SREM', KEYS[1], ARGV[1])
end

-- Only news is announced, because the gateway repeats every status when it restarts.
local game_id = redis.call('GET', KEYS[2])
if changed == 1 and game_id then
    -- Anyone following the game ignores versions that they have already seen.
    redis.call('HINCRBY', 'game:' .. game_id, 'version', 1)
    redis.call('PUBLISH', ARGV[3], game_id)
end

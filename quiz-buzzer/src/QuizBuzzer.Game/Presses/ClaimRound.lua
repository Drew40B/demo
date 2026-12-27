-- Claims a round for a buzzer. Redis runs this as one indivisible step,
-- so two presses can never both win.
--
-- KEYS: game hash, players hash, lockouts set
-- ARGV: round ID, buzzer ID, reaction time in milliseconds, channel for announcing changes, game ID
-- Returns the name of a PressResult.

-- A missing field is returned as false, so winner is false until the round is claimed.
local round_id, winner = unpack(redis.call('HMGET', KEYS[1], 'round_id', 'winner'))

-- The press is late: its round has closed, or the question or game has ended.
if round_id ~= ARGV[1] then
    return 'RoundNotCurrent'
end

-- The buzzer may have been removed after the service looked up its game.
if redis.call('HEXISTS', KEYS[2], ARGV[2]) == 0 then
    return 'NotAssigned'
end

if winner then
    -- The winning press may be sent again if its first reply was lost.
    if winner == ARGV[2] then
        return 'Won'
    end
    return 'AlreadyClaimed'
end

-- The player has already answered this question wrongly.
if redis.call('SISMEMBER', KEYS[3], ARGV[2]) == 1 then
    return 'LockedOut'
end

-- Every check passed, so this press wins.
redis.call('HSET', KEYS[1], 'winner', ARGV[2], 'reaction_ms', ARGV[3])
-- A host action that loaded the game before this claim must not overwrite it.
redis.call('HINCRBY', KEYS[1], 'version', 1)
redis.call('PUBLISH', ARGV[4], ARGV[5])
return 'Won'

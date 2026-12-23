local HEIGHT = 200

local function CreateFloor(x: number, size: number): Part
	local floor = Instance.New("Part")
	floor.Anchored = true
	floor.Size = Vector3.New(size, 1, size)
	floor.Position = Vector3.New(x, HEIGHT, 0)
	floor.Parent = Environment
	return floor
end

local function CreateNPC(x: number, z: number): NPC
	local npc = Insert:DefaultNPC()
	npc.Parent = Environment
	npc.Position = Vector3.New(x, HEIGHT + 4, z)
	return npc
end

-- Physics can run slower than real time, so conditions get plenty of time
local function WaitUntil(condition: () -> boolean, message: string)
	for _ = 1, 200 do
		if condition() then
			return
		end
		wait(0.05)
	end
	error(message)
end

function Entry()
	local floor = CreateFloor(0, 40)
	local restFloor = CreateFloor(100, 10)
	local resting = CreateNPC(100, 0)
	local walkers = { CreateNPC(15, 8), CreateNPC(-15, 8) }

	WaitUntil(function()
		return resting.IsOnGround and walkers[1].IsOnGround and walkers[2].IsOnGround
	end, "NPCs did not land")

	-- Destinations set before the navigation mesh exists are still reached
	for _, walker in walkers do
		walker:SetNavDestination(Vector3.New(walker.Position.X, HEIGHT, -8))
		wait(0.05)
	end
	Environment:RebuildNavMesh()

	WaitUntil(function()
		return walkers[1].NavDestinationReached and walkers[2].NavDestinationReached
	end, "NPCs did not reach their destination")
	for _, walker in walkers do
		assert(math.abs(walker.Position.Z + 8) < 3, "NPC finished away from its destination")
	end

	-- An NPC that has been standing still falls once its floor is gone
	assert(resting.IsOnGround, "NPC does not stand still")
	restFloor:Destroy()
	WaitUntil(function()
		return not resting.IsOnGround and resting.Position.Y < HEIGHT
	end, "NPC did not fall")

	resting:Destroy()
	for _, walker in walkers do
		walker:Destroy()
	end
	floor:Destroy()
end

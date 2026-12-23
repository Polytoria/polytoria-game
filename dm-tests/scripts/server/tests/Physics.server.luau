local HEIGHT = 300

local function CreatePart(x: number, anchored: boolean, parent: Instance?): Part
	local part = Instance.New("Part")
	part.Position = Vector3.New(x, HEIGHT, 0)
	part.Anchored = anchored
	part.Parent = parent or Environment
	return part
end

local function CreateWeld(part0: Part, part1: Part): Weld
	local weld = Instance.New("Weld")
	weld.Part0 = part0
	weld.Part1 = part1
	weld.Parent = part0
	return weld
end

local function CountHits(hits, instance: Instance): number
	local count = 0
	for _, hit in hits do
		if hit.Instance == instance then
			count += 1
		end
	end
	return count
end

function Entry()
	local folder = Instance.New("Folder")
	folder.Parent = Environment

	-- A weld holds when one of its parts is moved in the tree
	local movedBase = CreatePart(0, true, folder)
	local moved = CreatePart(3, false, folder)
	CreateWeld(movedBase, moved)
	moved.Parent = Environment
	moved.Parent = folder

	-- A weld forms when a part is parented after it
	local lateBase = CreatePart(10, true, folder)
	local late = Instance.New("Part")
	CreateWeld(lateBase, late)
	late.Position = Vector3.New(13, HEIGHT, 0)
	late.Anchored = false
	late.Parent = folder

	-- A weld without parent does not come back when its part is moved
	local looseBase = CreatePart(20, true, folder)
	local loose = CreatePart(23, false)
	CreateWeld(looseBase, loose).Parent = nil
	loose.Parent = folder

	-- A part with a touch area is still only hit once, a destroyed tool not at all
	local target = CreatePart(30, true, folder)
	target.Touched:Connect(function() end)
	local tool = Instance.New("Tool")
	tool.Position = Vector3.New(30, HEIGHT + 5, 0)
	tool.Parent = target
	tool.Anchored = true

	-- Physics can run slower than real time, so the loose part tells when a part without weld has fallen
	for _ = 1, 100 do
		if loose.Position.Y < HEIGHT - 3 then
			break
		end
		wait(0.1)
	end

	assert(loose.Position.Y < HEIGHT - 3, "weld without parent holds its part")
	assert(math.abs(moved.Position.Y - HEIGHT) < 0.1, "weld does not hold a moved part")
	assert(math.abs(late.Position.Y - HEIGHT) < 0.1, "weld does not hold a part that is parented late")

	tool:Destroy()
	wait(0.1)

	local hits = Environment:RaycastAll(Vector3.New(30, HEIGHT + 20, 0), Vector3.New(0, -1, 0), 40)
	assert(CountHits(hits, target) == 1, "part was not hit once")
	assert(math.abs(hits[1].Distance - 19.5) < 0.1, "destroyed tool left its collision behind")

	folder:Destroy()
end

function Entry()
	local root = Folder.New(Environment)
	local n = Instance.New("IntValue", root)
	local changes = 0
	local connection = n.PropertyChanged:Connect(function(key)
		assert(key == "Value")
		changes += 1
	end)
	n.Value = -2.75
	assert(n.Value == -2)
	n.Value = "17"
	assert(n.Value == 17)
	connection:Disconnect()
	n.Value = 42
	assert(changes == 2)
	assert(not pcall(function() n.Value = nil end))
	assert(n.Value == 42)

	local enabled = BoolValue.New(root)
	enabled.Value = true
	assert(enabled.Value == true)
	local v = Vector3Value.New(root)
	v.Value = Vector3.New(1, 2, 3)
	assert(v.Value == Vector3.New(1, 2, 3))
	local u = Vector2Value.New(root)
	u.Value = Vector2.New(4, 5)
	assert(u.Value == Vector2.New(4, 5))
	local color = ColorValue.New(root)
	color.Value = Color.New(0.125, 0.25, 0.5)
	local copy = color.Value
	copy.G = 0.75
	assert(copy.G == 0.75 and color.Value.G == 0.25)
	color.Value = copy
	assert(color.Value.G == 0.75)
	assert(not pcall(function() color.Value = u.Value end))
	local q = QuaternionValue.New(root)
	q.Value = Quaternion.Identity
	assert(q.Value.W == 1)
	local rotation = Quaternion.New(0, 0, 2, 0)
	assert(rotation * q.Value == Quaternion.New(0, 0, 1, 0))
	rotation.X, rotation.Y, rotation.Z, rotation.W = 1, 2, 3, 4
	assert(rotation == Quaternion.New(1, 2, 3, 4))
	assert((rotation + q.Value) - q.Value == rotation)
	local xy = Vector2.New(2, 4)
	assert(xy * 2 == 2 * xy and xy / 2 == Vector2.New(1, 2))
	assert((xy + xy) * xy == Vector2.New(8, 32))
	assert((xy - xy) == Vector2.Zero)
	xy.X, xy.Y = 5, 6
	assert(xy.X == 5 and xy.Y == 6)
	local rgba = Color.New(0.25, 0.5, 0.75, 0.5)
	assert(rgba * 0.5 == Color.New(0.125, 0.25, 0.375, 0.5))
	assert((rgba + rgba) - rgba == rgba)
	rgba.R, rgba.G, rgba.B, rgba.A = 1, 0, 0.25, 0.75
	assert(rgba.R == 1 and rgba.G == 0 and rgba.B == 0.25 and rgba.A == 0.75)
	assert(not pcall(function() rgba.A = nil end))
	assert(not pcall(function() return rgba + nil end))
	assert(not pcall(function() return xy + rgba end))

	local find = root.FindChild
	assert(find("IntValue") == n)
	assert(root:FindChild("IntValue") == n)
	assert(root:WaitChild("IntValue") == n)
	assert(root:WaitChild("IntValue", 0.1) == n)
	n.Name = "Name"
	assert(root.Name == n)
	n.Name = "Renamed"
	assert(type(root.Name) == "string")
	assert(root[1] == n)
	assert(root:FindChild("missing") == nil)
	assert(root:FindChild("Renamed\000suffix") == nil)
	assert(root:FindChild("Renamed") == n)
	local text = StringValue.New(root)
	for _, name in { "abcd", "axyd", "abcd", "München", "東京", "🐈", "", string.rep("a", 65) } do
		text.Value = name
		assert(text.Value == name)
	end

	local event = BindableEvent.New(root)
	local captured
	event.Invoked:Connect(function(...)
		captured = table.pack(...)
	end)
	event:Invoke(1, true, nil, "four", 5, n, v.Value)
	assert(captured.n == 7 and captured[3] == nil and captured[6] == n)
	assert(captured[7] == v.Value)
	event:Invoke()
	assert(captured.n == 0)
	event:Invoke(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, nil, 12)
	assert(captured.n == 12 and captured[11] == nil and captured[12] == 12)

	local shared = root.Shared
	shared.sparse = { [1] = "one", [3] = "three", [100] = "hundred" }
	local sparse = shared.sparse
	assert(sparse[1] == "one" and sparse[2] == nil and sparse[3] == "three" and sparse[100] == "hundred")
	shared.mixed = { "first", "second", [0] = 0, [1.5] = 3, label = "word", [8] = 8 }
	local mixed = shared.mixed
	assert(mixed[1] == "first" and mixed[2] == "second" and mixed[0] == 0)
	assert(mixed.label == "word" and mixed[8] == 8 and mixed[1.5] == 3)
	local inner = { value = 5 }
	local nested = { inner, inner }
	nested[3] = nested
	shared.nested = nested
	local result = shared.nested
	assert(result[1].value == 5 and result[2].value == 5 and result[3] == nil)
	assert(json.serialize({}) == "{}")
	local parsed = json.parse('{"obj":{"x":[1,-2.5,true,false,null,"🦉"]},"key":1,"key":2}')
	assert(parsed.key == 2 and #parsed.obj.x == 6 and parsed.obj.x[2] == -2.5)
	assert(parsed.obj.x[3] and not parsed.obj.x[4] and json.isNull(parsed.obj.x[5]))
	assert(parsed.obj.x[6] == "🦉")
	assert(json.isNull(json.parse("null")))
	assert(not pcall(function() json.parse("invalid") end))
	assert(not pcall(function() json.parse('{"obj":[1,2,1e60]}') end))
	assert(json.parse('{"ok":true}').ok)
	root:Destroy()
end

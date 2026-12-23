function Entry()
	assert(Vector2.One * 2 == Vector2.New(2, 2))
	assert(Vector2.New(1, 1) * 2 == Vector2.New(2, 2))
	assert(Vector3.One * 2 == Vector3.New(2, 2, 2))
	assert(Vector3.New(1, 1, 1) * 2 == Vector3.New(2, 2, 2))

	-- Rotating must not change the size, not even a little each time
	local part = Part.New(Environment)
	part.Anchored = true
	part.Size = Vector3.New(3, 4, 5)
	for i = 1, 2000 do
		part:RotateAround(Vector3.New(0, 0, 0), Vector3.New(1, 2, 3), 7)
	end
	local size = part.Size
	part:Destroy()
	assert(math.abs(size.x - 3) < 0.00001 and math.abs(size.y - 4) < 0.00001 and math.abs(size.z - 5) < 0.00001)
end

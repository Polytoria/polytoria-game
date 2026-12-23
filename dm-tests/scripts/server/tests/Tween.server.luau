function Entry()
	local tw = Tween:NewTween()

	tw:TweenNumber(0, 1, 0.5, function(a0: number) end)

	Tween:NewTween()
		:TweenColor(Color.New(0), Color.New(1), 0.5, function(c: Color) end)
		:TweenVector2(Vector2.New(-5), Vector2.New(5, 3), 0.5, function(v2: Vector2) end)
		:Chain()
		:Interval(0.5)
		:TweenQuaternion(Quaternion.Euler(45, 90, 15), Quaternion.Euler(-15, -24, -32), 0.5, function(q) end)

	-- A running tween keeps its function when a signal disconnects it
	local event: BindableEvent = BindableEvent.New(Environment)
	local value = 0
	local function set(to: number)
		value = to
	end

	event.Invoked:Connect(set)
	Tween:NewTween():TweenNumber(0, 1, 0.2, set)
	event.Invoked:Disconnect(set)
	for _ = 1, 40 do
		if value == 1 then
			break
		end
		wait(0.05)
	end
	assert(value == 1)
end

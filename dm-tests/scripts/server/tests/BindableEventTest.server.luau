function Entry()
	local bindable: BindableEvent = BindableEvent.New(Environment)
	local passes = false

	bindable.Invoked:Connect(function(a, b, c)
		assert(a == "hi")
		assert(b == 123)
		assert(c == Vector3.New(1, 4, 2))
		passes = true
	end)
	bindable:Invoke("hi", 123, Vector3.New(1, 4, 2))

	wait(0)
	assert(passes)

	-- A function passed through the event gets exactly the given arguments
	local functions: BindableEvent = BindableEvent.New(Environment)
	local counts = {}

	functions.Invoked:Connect(function(f)
		f()
		f(1)
		f(1, nil, 3)
	end)
	functions:Invoke(function(...)
		table.insert(counts, select("#", ...))
	end)
	wait(0)
	assert(table.concat(counts, ",") == "0,1,3")
end

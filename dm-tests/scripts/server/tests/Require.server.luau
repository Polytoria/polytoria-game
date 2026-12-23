function Entry()
	local requirez = require(script.RequireTarget)
	assert(requirez:Hello() == 2)
	assert(requirez.a == 1)
	requirez.a = 2

	local requirez2 = require(script.RequireTarget)
	assert(requirez2.a == 2)

	do
		-- Threads that require a module while it loads get the same result
		local target = script.RequireTarget:Clone(script)
		local modules = {}
		for i = 1, 3 do
			spawn(function()
				modules[i] = require(target)
			end)
		end
		assert(#modules == 0)
		wait(0.1)
		assert(#modules == 3 and modules[1] == modules[2] and modules[2] == modules[3])
	end

	do
		-- Closing a module stops its coroutines, but not the scripts that still use its values
		local target = script.RequireTarget:Clone(script)
		local module = require(target)
		coroutine.resume(module.thread)
		target:Destroy()
		assert(module.waitChild(Environment, Part.New(Environment).Name) ~= nil)
		wait(0.1)
		assert(module.a == 1)
	end
end

-- Loading takes a while, so other threads can require this module before it is done
wait()
assert(require(script) == nil, "a module can't wait for itself")

local module = {
	a = 1,
	waitChild = Environment.WaitChild,
}

module.thread = coroutine.create(function()
	wait()
	module.a = 3
end)

function module:Hello()
	assert(_SERVER == true)
	assert(_CLIENT == false)
	assert(script == ScriptService.Tests.Require.RequireTarget)
	return 2
end

return module

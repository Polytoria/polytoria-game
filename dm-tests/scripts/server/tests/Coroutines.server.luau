function Entry()
	do
		local c1 = false
		local c2 = false
		local c3 = false
		local c4 = false

		local co = coroutine.create(function()
			c2 = true
			coroutine.yield()
			c4 = true
		end)

		c1 = true
		coroutine.resume(co)
		c3 = true
		coroutine.resume(co)

		assert(c1, "c1 is false")
		assert(c2, "c2 is false")
		assert(c3, "c3 is false")
		assert(c4, "c4 is false")
	end

	do
		local co = coroutine.create(function()
		end)

		coroutine.resume(co)

		local ok, err = coroutine.resume(co)
		assert(ok == false)
		assert(type(err) == "string")
	end

	do
		local c1 = false
		local c2 = false
		local c3 = false

		local co = coroutine.create(function()
			c1 = true
			wait()
			c2 = true
		end)

		coroutine.resume(co)
		assert(c1, "c1 is false")
		assert(c2 == false)
		wait()
		assert(c2, "c2 is false")
		c3 = true
		assert(c3, "c3 is false")
	end

	do
		-- wait yields no immediate values to the coroutine caller, then returns
		-- the elapsed time when the scheduler resumes the waiting thread.
		local elapsed = nil
		local co = coroutine.create(function()
			elapsed = wait()
		end)

		local resumeResults = table.pack(coroutine.resume(co))
		assert(resumeResults.n == 1, "wait leaked a value while yielding")
		assert(resumeResults[1] == true, "coroutine failed to start")

		wait()
		assert(type(elapsed) == "number", "wait did not return elapsed time")
		assert(elapsed >= 0, "wait returned a negative elapsed time")
	end

	do
		local c1 = false
		local c2 = false
		local c3 = false
		local c4 = false

		local f = coroutine.wrap(function()
			c2 = true
			coroutine.yield()
			c4 = true
		end)

		c1 = true
		f()
		c3 = true
		f()

		assert(c1, "c1 is false")
		assert(c2, "c2 is false")
		assert(c3, "c3 is false")
		assert(c4, "c4 is false")
	end

	do
		local c1 = false
		local c2 = false

		local f = coroutine.wrap(function()
			c1 = true
			wait()
			c2 = true
		end)

		f()
		assert(c1, "c1 is false")
		assert(c2 == false)
		wait()
		assert(c2, "c2 is false")
	end

	do
		local c1 = false
		local c2 = false
		local c3 = false
		local value: IntValue = Instance.New("IntValue")

		value.Changed:Connect(function()
			spawn(function()
				c1 = true
				wait()
				c2 = true
			end)
			c3 = true
		end)

		value.Value = 1
		assert(c1, "c1 is false")
		assert(c2 == false)
		assert(c3, "c3 is false")
		wait()
		assert(c2, "c2 is false")
	end

	do
		local co = coroutine.create(function(a)
			local b = coroutine.yield(a + 1)
			return b + 1
		end)

		local ok, result = coroutine.resume(co, 4)
		assert(ok)
		assert(result == 5)

		ok, result = coroutine.resume(co, 9)
		assert(ok)
		assert(result == 10)
	end

	do
		-- Functions that finish right away must not end the resume early
		local co = coroutine.create(function()
			pcall(function() end)
			coroutine.yield(5)
			Part.New(Environment):Destroy()
			return 6, 7
		end)

		local results = table.pack(coroutine.resume(co))
		assert(results.n == 2 and results[1] == true and results[2] == 5)

		results = table.pack(coroutine.resume(co))
		assert(results.n == 3 and results[2] == 6 and results[3] == 7)

		local generator = coroutine.wrap(function()
			for i = 1, 3 do
				pcall(function() end)
				coroutine.yield(i)
			end
		end)
		assert(generator() == 1 and generator() == 2 and generator() == 3)
		generator()
		assert(pcall(generator) == false)
	end

	do
		local failure = { code = 1 }
		local co = coroutine.create(function()
			pcall(function() end)
			error(failure)
		end)

		local ok, err = coroutine.resume(co)
		assert(ok == false and err == failure)
		assert(coroutine.status(co) == "dead")

		ok, err = coroutine.resume(co)
		assert(ok == false and type(err) == "string")
	end

	do
		-- pcall keeps the results and errors of its function
		local failure = { code = 1 }
		local ok, err = pcall(error, failure)
		assert(ok == false and err == failure)

		ok, err = pcall(function()
			wait()
			error(failure)
		end)
		assert(ok == false and err == failure)

		local results = table.pack(pcall(error))
		assert(results.n == 2 and results[1] == false and results[2] == nil)

		results = table.pack(pcall(function()
			return wait() >= 0, nil, "last", nil
		end))
		assert(results.n == 5 and results[2] == true and results[4] == "last")

		-- A yield ends the call
		results = table.pack(pcall(function()
			coroutine.yield(1, 2)
		end))
		assert(results.n == 3 and results[2] == 1 and results[3] == 2)
	end

	do
		-- Nothing has to yield here, so this works in functions that can't
		local folder = Folder.New(Environment)
		Part.New(folder).Name = "Child"

		local list = { 3, 1, 2 }
		table.sort(list, function(a, b)
			local ok, result = pcall(function()
				Part.New(folder):Destroy()
				return folder:WaitChild("Child") ~= nil and a < b
			end)
			return ok and result
		end)
		assert(list[1] == 1 and list[2] == 2 and list[3] == 3)
		assert(select("#", folder:Destroy()) == 0)
	end

	do
		local resumed = {}
		for i = 1, 3 do
			spawn(function()
				wait()
				table.insert(resumed, i)
				wait()
				table.insert(resumed, i)
			end)
		end

		local forever = true
		spawn(function()
			wait(math.huge)
			forever = false
		end)

		repeat
			wait()
		until #resumed == 6
		assert(table.concat(resumed, " ") == "1 2 3 1 2 3")
		assert(forever, "wait(math.huge) ended")
	end

	do
		-- Very short waits must not keep the engine from continuing
		local waiting = true
		local count = 0
		for _ = 1, 5 do
			spawn(function()
				while waiting do
					wait(0.00001)
					count += 1
				end
			end)
		end

		wait(0.1)
		waiting = false
		assert(count > 0)
	end
end

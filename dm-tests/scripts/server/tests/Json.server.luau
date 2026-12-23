function Entry()
	assert(json.isNull(nil))
	assert(json.isNull(json.null()))

	assert(json.serialize(nil) == "null")
	assert(json.serialize(json.null()) == "null")
	assert(json.serialize({ a = json.null() }) == '{"a":null}')

	local p = json.parse('{"x":null}')
	assert(json.isNull(p.x))
	assert(json.serialize(p) == '{"x":null}')

	local t1 = { a = "hello", b = { c = "hi" } }
	local reparse = json.parse(json.serialize(t1))
	assert(reparse.a == t1.a)
	assert(reparse.b.c == t1.b.c)

	for _, n in { math.pi, 0.1, 1e40, 1e-30, 2 ^ 53 - 1, -5 } do
		assert(json.parse(json.serialize(n)) == n)
	end

	assert(json.serialize({}) == "{}")
	assert(json.serialize({ 1, nil, 3 }) == "[1,null,3]")
	assert(json.serialize({ [3] = 1 }) == "[null,null,1]")
	assert(json.serialize({ { 1 }, { a = { 2 } } }) == '[[1],{"a":[2]}]')
	assert(json.serialize({ 1, 2, a = 3 }) == '{"1":1,"2":2,"a":3}')
	assert(json.serialize({ [2 ^ 30] = 1 }) == '{"1073741824":1}')
	assert(json.parse(json.serialize({ [2000] = 1 }))[2000] == 1)

	assert(#json.parse(json.serialize("a\0b")) == 3)
end

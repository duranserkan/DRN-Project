def approved_node($current; $next; $requested):
  def pin:
    rtrimstr("\n") |
    if test("^(0|[1-9][0-9]*)([.](0|[1-9][0-9]*)){2}\\z") then .
    else error("Expected an exact Node release") end;
  def parts: split(".") | map(tonumber);
  ($current | pin) as $active |
  ($next | pin) as $candidate |
  ($requested | pin) as $version |
  if $version == $active then $active
  elif $version == $candidate and ($candidate | parts) > ($active | parts)
  then $candidate
  else error("Approve next-node-version on the protected base branch before upgrading Node") end;

def matching_engines($version; $manifest; $lock):
  ($manifest | length) == 1 and ($lock | length) == 1 and
  $manifest[0].engines.node == $version and $lock[0].packages[""].engines.node == $version;

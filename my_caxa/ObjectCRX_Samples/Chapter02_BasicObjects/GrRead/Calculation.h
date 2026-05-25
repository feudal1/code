#pragma once
class CCalculation
{
public:
	CCalculation(void);
	~CCalculation(void);
public:
	static CRxGePoint3d CCalculation::PolarPoint(const CRxGePoint3d& pt, double angle,
		double distance);
	static double CCalculation::PI();
	static CRxGePoint3d CCalculation::RelativePoint(const CRxGePoint3d& pt,
		double x, double y);
};


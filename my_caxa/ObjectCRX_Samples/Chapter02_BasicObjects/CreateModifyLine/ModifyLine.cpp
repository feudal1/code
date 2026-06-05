#include "StdAfx.h"
#include "ModifyLine.h"


CModifyLine::CModifyLine(void)
{
}


CModifyLine::~CModifyLine(void)
{
}

CDraft::ErrorStatus  CModifyLine::ChangeColor(CRxDbObjectId lineid,CAXA::UInt16 colorindex)
{
	CRxDbEntity *pEntity;
	// 打开图形数据库中的对象
	acdbOpenObject(pEntity,lineid,CRxDb::kForWrite);
	// 修改实体的颜色
	pEntity->setColorIndex(colorindex);


	// 用完之后，及时关闭
    pEntity->close();
	return CDraft::eOk;

}